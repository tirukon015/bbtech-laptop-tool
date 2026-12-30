#ifndef BBTECH_CSMART_H
#define BBTECH_CSMART_H
#include <IOKit/IOKitLib.h>
#include <stdint.h>

/// Reads the 512-byte NVMe SMART/Health log of a drive. Read-only; needs no administrator rights. 0 = success.
int bb_nvme_smart(io_service_t service, uint8_t out[512]);
/// Reads the 512-byte ATA SMART data of a SATA drive. Read-only. 0 = success.
int bb_ata_smart(io_service_t service, uint8_t out[512]);
#endif
