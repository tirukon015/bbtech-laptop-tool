# BBTech Laptop Tool and Inspection Hub 2.5.0

Adds **API & Environments** to 2.4.3. Guide and first setup: [API-ENVIRONMENTS.md](API-ENVIRONMENTS.md).

## What is new

| Part | Change |
|---|---|
| Hub | Several API profiles with their own environment, credential, credential type, timeout and connection test; one default per kind; a setup list |
| Hub | A profile per USB; every sending records the profile and environment that received it |
| Hub | One address cannot be two environments |
| Hub | One way of sending to ITMS (from the laptop, or the Hub relay). The relay reads the default ITMS profile |
| Hub | An admin API key with named administrators is refused to anyone else |
| Desktop | Uses the profile's credential type and timeout; keeps a request with the environment it was first sent to; reports the environment |
| Database | Migration 021. It only adds columns, one index and one setting |

## Compatibility

- Hub 2.5.0 serves desktop 2.3.1 to 2.4.3 unchanged. `/v2/itms/permission` and `/v2/itms/credential` gained fields.
- Desktop 2.5.0 works with Hub 2.4.3 as 2.4.3 did.
- Hub 2.4.3 starts on a database migrated by 2.5.0 (rollback).
- The server's `Itms__*` values are no longer needed. When present and complete they are still used by the relay.

## Nothing is switched on by this release

The existing ITMS profile stays as it was: disabled, without address or credential. No USB holds the permission.
The way of sending is "from the laptop". The relay stays off.

## What the owner enters

Everything is entered in the Hub under **System Settings › API & Environments**. No file is edited.

| System | Fields |
|---|---|
| ITMS staging | Address, credential (ITMS API key), environment Staging |
| ITMS production | Address, credential (its own ITMS API key), environment Production |
| Cloud service | Address, credential type, credential, test path, environment Cloud |

## Known limits

The limits of [RELEASE-2.4.3.md](RELEASE-2.4.3.md) still hold: the desktop program has not been run on a real
laptop, the EXE with tools has not been started on Windows, nothing was sent to a real ITMS, and the EXE is not
code-signed. In addition:

1. Profiles for systems other than ITMS are stored and tested only. The Laptop Tool sends laptops to ITMS profiles.
2. A profile is chosen per USB or by the default. There are no USB groups.
3. A laptop sent to ITMS from two different USBs is two requests. The Hub points it out under "Latest sendings" ("received 2 times in this environment") but does not stop the second one. One USB never sends the same laptop twice unless staff choose "Send again as a new request".
4. The connection test for ITMS was written against the ITMS contract 1.0 and checked with a stand-in, not the real ITMS.
5. There is still no read-only role in the Hub: every signed-in account is an administrator.
