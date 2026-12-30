#include "csmart.h"
#include <CoreFoundation/CoreFoundation.h>
#include <IOKit/IOCFPlugIn.h>
#include <IOKit/storage/ata/ATASMARTLib.h>
#include <stddef.h>
#include <string.h>

// The published interface of NVMeSMARTLib (IOKit/storage/nvme/NVMeSMARTLibExternal.h). Not every SDK ships that header,
// so its identifiers and the first functions are repeated here.
#define BB_NVME_USER_CLIENT CFUUIDGetConstantUUIDWithBytes(NULL, 0xAA, 0x0F, 0xA6, 0xF9, 0xC2, 0xD6, 0x45, 0x7F, 0xB1, 0x0B, 0x59, 0xA1, 0x32, 0x53, 0x29, 0x2F)
#define BB_NVME_INTERFACE CFUUIDGetConstantUUIDWithBytes(NULL, 0xCC, 0xD1, 0xDB, 0x19, 0xFD, 0x9A, 0x4D, 0xAF, 0xBF, 0x95, 0x12, 0x45, 0x4B, 0x23, 0x0A, 0xB6)
typedef struct BBNVMeInterface {
    IUNKNOWN_C_GUTS;
    UInt16 version;
    UInt16 revision;
    IOReturn (*SMARTReadData)(void *interface, void *data);
} BBNVMeInterface;

#if __has_include(<IOKit/storage/nvme/NVMeSMARTLibExternal.h>)
#include <IOKit/storage/nvme/NVMeSMARTLibExternal.h>
_Static_assert(offsetof(BBNVMeInterface, SMARTReadData) == offsetof(IONVMeSMARTInterface, SMARTReadData), "NVMeSMARTLib layout");
#endif

static IOCFPlugInInterface **open_plugin(io_service_t service, CFUUIDRef client) {
    IOCFPlugInInterface **plugin = NULL;
    SInt32 score = 0;
    return IOCreatePlugInInterfaceForService(service, client, kIOCFPlugInInterfaceID, &plugin, &score) == kIOReturnSuccess ? plugin : NULL;
}

int bb_nvme_smart(io_service_t service, uint8_t out[512]) {
    memset(out, 0, 512);
    IOCFPlugInInterface **plugin = open_plugin(service, BB_NVME_USER_CLIENT);
    if (!plugin) return 1;
    BBNVMeInterface **smart = NULL;
    int result = 2;
    if ((*plugin)->QueryInterface(plugin, CFUUIDGetUUIDBytes(BB_NVME_INTERFACE), (LPVOID *)&smart) == S_OK && smart) {
        result = (*smart)->SMARTReadData(smart, out) == kIOReturnSuccess ? 0 : 3;
        (*smart)->Release(smart);
    }
    IODestroyPlugInInterface(plugin);
    return result;
}

int bb_ata_smart(io_service_t service, uint8_t out[512]) {
    memset(out, 0, 512);
    IOCFPlugInInterface **plugin = open_plugin(service, kIOATASMARTUserClientTypeID);
    if (!plugin) return 1;
    IOATASMARTInterface **smart = NULL;
    int result = 2;
    if ((*plugin)->QueryInterface(plugin, CFUUIDGetUUIDBytes(kIOATASMARTInterfaceID), (LPVOID *)&smart) == S_OK && smart) {
        ATASMARTData data;
        _Static_assert(sizeof(ATASMARTData) == 512, "ATA SMART data is 512 bytes");
        if ((*smart)->SMARTReadData(smart, &data) == kIOReturnSuccess && (*smart)->SMARTValidateReadData(smart, &data) == kIOReturnSuccess) {
            memcpy(out, &data, 512);
            result = 0;
        } else result = 3;
        (*smart)->Release(smart);
    }
    IODestroyPlugInInterface(plugin);
    return result;
}
