# API & Environments (2.5.0)

**System Settings › API & Environments** in the Inspection Hub holds every address and credential the system sends
to. Laptops are never configured by hand: each USB receives what it may use at its next sync.

## What a profile is

| Field | Meaning |
|---|---|
| Name | Your name for it, for example "ITMS staging" |
| What it is | **ITMS** (laptops are sent here), Inspection Hub, Cloud service, Other system. Fixed when the profile is created |
| Environment | Staging, Production, Cloud, Custom or Test. Shown as a coloured mark everywhere the profile appears |
| Address | `https://...` without a path. HTTPS only |
| API version | Optional note, for example `1.0` |
| Credential type | API key in a header (ITMS standard: `x-itms-api-key`), Bearer token, or user name and password |
| Credential | 16 to 500 characters. Stored encrypted, never shown again; only its last four characters stay visible |
| Timeout | 3 to 120 seconds |
| Test path | Systems other than ITMS: the address read by Test connection, for example `/health` |
| Enabled | Off until an address and a credential are saved |

Each profile also shows: connection test result, last success, last sending, last error, and its own change history.

## First setup

1. Open **System Settings › API & Environments**. The **Setup** list shows what is missing.
2. Open the profile **ITMS laptop intake** (the default), or press **Add profile** for another system.
3. Enter the **address**, choose the **environment**, save.
4. Enter the **credential**, press **Save credential**.
5. Press **Test connection**. For ITMS nothing is created: an empty request is sent, which ITMS refuses after it
   has accepted the key.
6. Tick **Enabled**, save.
7. Open a USB under **USB Management**, section **Sending to ITMS**: press **Allow direct ITMS submission** and,
   when there is more than one ITMS profile, choose the USB's profile.

Repeat 2 to 6 for each system: staging ITMS, production ITMS, a cloud service.

## Which profile a USB uses

- A USB with a profile of its own (chosen on the USB's page) sends there.
- Every other USB sends to the **default** ITMS profile. **Make default** is on each profile's page.
- A USB sends only when it is active, holds the permission, and its profile is enabled with a readable credential.

## Environment safety

| Rule | How it is enforced |
|---|---|
| A staging profile cannot point at production | One address cannot be saved in two environments |
| Credentials are not shared | Each profile has its own; nothing copies one to another |
| A USB receives only its own environment | The Hub hands a USB the address and key of its profile only |
| Every sending names its environment | Recorded with the outcome, shown under "Latest sendings" and on the USB's page |
| A queued laptop does not change system | A request that was tried in one environment is never sent to another under the same request id. For the new environment the laptop gets a new request |
| No key on a USB | Address and key stay in the program's memory and are fetched again at each start |
| Production is visible | Red PRODUCTION mark in the Hub; the Laptop Tool names a non-production system in its send window |

## One way of sending to ITMS

**How laptops reach ITMS** on the same page chooses one of two ways. The other one refuses to send.

| | From the laptop (default) | Hub relay |
|---|---|---|
| Sends | the detected specification, from DETECT | sealed inspections, from the Hub |
| To | the USB's ITMS profile | the default ITMS profile |
| Needs | the permission on each USB | "Send records to ITMS" in Settings |

The relay no longer needs `Itms__*` values in the server's environment file: it reads the default ITMS profile.
Values still present there are used only when they are complete.

## When a change reaches a laptop

| Change | Takes effect |
|---|---|
| Profile switched off, credential removed, permission withdrawn | At once: the Hub hands out nothing from that moment |
| New address, credential, credential type, timeout, profile, permission | At the laptop's next sync (every start, and every few minutes online) |
| No connection | The laptop keeps inspecting and saving. Sendings wait on the USB and go out after the next sync |
| A system that does not speak the ITMS contract 1.0 | Needs a new program version |

## Other systems (Inspection Hub, Cloud, Other)

These profiles are stored, encrypted and tested like ITMS profiles, and one per kind is the default. The Laptop
Tool sends laptops only to ITMS profiles. What should be sent to a cloud service, and in which form, must be
agreed before such a profile can be used for more than a connection test.

## Laptop Tool and Hub versions

| Laptop Tool | Hub | Result |
|---|---|---|
| 2.5.0 | 2.5.0 | Everything above |
| 2.4.x | 2.5.0 | Sends to its profile with the standard header and a 15 second timeout. The Hub records the environment from the USB's profile at the time of the report |
| 2.5.0 | 2.4.3 | Works as 2.4.3: one ITMS connection |

## Audit

Every change is in the audit log with who and when: profile created, changed, archived, default changed, credential
set, rotated or removed (never the credential itself), connection tested, profile assigned to a USB, permission
granted or withdrawn, sending path changed.

## USB groups (2.7.0)

A group (USB Management › Groups) can carry one ITMS profile for all its USBs. The profile a USB sends to is decided
in this order:

1. the USB's own profile, if one was chosen on the USB's page;
2. otherwise the profile of the USB's group, if the USB is in a group and the group has one;
3. otherwise the default ITMS profile.

A group grants nothing: each USB still needs "Allow direct ITMS submission" on its own page. Only a Super Admin can
choose a group's profile. A profile that a group or a USB uses cannot be archived. A group can be archived only when
it is empty, so no USB changes where it sends without someone moving it.

## 2.9.0: one integration platform

Connections, routing, backups, the two delivery queues (ITMS and employee performance), the address guard and the
employee performance format are described in [INTEGRATIONS.md](INTEGRATIONS.md). Profiles on this page are the same
connections: a profile is an ITMS connection. The routing order is unchanged: the USB's own connection, else its
group's, else the default.
