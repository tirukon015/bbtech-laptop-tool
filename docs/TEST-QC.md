# TEST / QC

## Version 2.3.0

This section describes the current tests; the rest of the page is kept for the rules that did not change.

- **Opening a test** is one click from Hardware, Software / QC or a checklist. The result is saved when PASS, WARNING, FAIL,
  COULD NOT CHECK or Skip is pressed. A test can be repeated at any time; every result stays in the history.
- **WARNING**: works, with a condition the next person should know; write it in the note. **COULD NOT CHECK**: tried, but it
  could not be judged. Neither counts as passed in the QC decision.
- **Compatibility:** the older `/v1` sync interface does not know these two. It receives `NOT TESTED` with a note starting
  `[WARNING]` or `[COULD NOT CHECK]`; the app turns it back into the real result when history is loaded.

| Test | What decides | What the app asks or blocks |
|---|---|---|
| Keyboard (Hardware and Software) | Every key seen once | All keys go to the test, not to the buttons. PASS with missing or held keys asks for confirmation, because some keyboards lack a key |
| Hotkeys | Ctrl, Shift and Alt with a letter, and the Windows key | PASS is suggested only after all four |
| Touchpad (both) | [TOUCHPAD-TESTING.md](TOUCHPAD-TESTING.md) | PASS needs every check this touchpad supports |
| Display, Screen colour | The technician looks at full-screen patterns | PASS before all patterns were shown asks for confirmation |
| Battery | Health and the charger steps | Measured rules, unchanged (`MeasuredResultRules`) |
| SSD | Measured health of the Windows drive | Measured rules, unchanged |

**Still to be checked on Windows:** every screen in light and dark, scaling from 100 to 200 %, the keyboard test with a
focused button, the Windows key and Print Screen, and the list in TOUCHPAD-TESTING.md.

> **Subsystem reference.** The current system is described in [ARCHITECTURE.md](ARCHITECTURE.md) (version 2.1.1), which
> wins where this document differs. Mentions of operator logins, an admin PIN, a Settings window or desktop-to-ITMS
> sending refer to versions before 2.0.

Primary users: QC staff. Source: `UI/Views/TestView.xaml(.cs)`, `Services/InspectionManager.cs`, `Test/TestSession.cs`, `src/BBTech.Core/Testing/*`, `UI/Tests/*`.

## 1. Workflow

```mermaid
flowchart TD
    A[TEST] --> B[Tested By preselected<br/>from USB settings]
    B --> C[Identify laptop<br/>+ open laptop store]
    C -->|unfinished inspection| R{Resume or<br/>Start new?}
    C -->|identity conflict| X{Separate record or<br/>test without saving?}
    C --> D[Choose TEST MODE]
    R --> D
    X --> D
    D --> E[Run tests<br/>each result saved immediately]
    E --> F[COMPLETE INSPECTION]
    F --> G[Immutable history on the laptop]
```

## 2. Tested By (operator)

- The operator is chosen once in **TESTED BY** and saved on the USB, so it stays selected for the next laptops and after restarts.
- Changing it affects **new** inspections only. An inspection in progress keeps the name and role of the person who started it.
- Running a test without a selected operator prompts the user to choose one. If no operators exist, an admin must add them first.

See [OPERATOR-MANAGEMENT.md](OPERATOR-MANAGEMENT.md).

## 3. Test modes

| Mode | Selected tests |
|---|---|
| **REQUIRED** (default for each new inspection) | **Display, Sound, Keyboard, Battery**: mandatory and cannot be removed. **+ Add Tests** adds any other test; added tests can be removed. |
| **ALL TESTS** | Every test in the catalog. It is built from the `HardwareTest` enum, so tests added in future versions are included automatically. |

- **Leaving ALL TESTS:** removing a test turns the plan into REQUIRED mode with the remaining selection. Clicking REQUIRED resets to the four required tests.
- **Removing a test that has a result:** asks for confirmation. The test is then recorded as "removed from this inspection" and is not counted.

### Tests implemented

| Test | Verification |
|---|---|
| Display | Full-screen colour, gradient and grid patterns, plus an operator checklist |
| Sound (speaker) | Left-only and right-only tones, both, frequency sweep, and the BBTech test media played inside the app, plus a checklist |
| Keyboard | Raw key messages; tested keys turn green; left/right Shift, Ctrl and Alt are distinguished; optional numeric keypad |
| Battery | BatteryInfoView health plus live charger unplug → re-plug detection |
| Touchpad | See [TOUCHPAD-TESTING.md](TOUCHPAD-TESTING.md) |
| Camera | DirectShow live preview inside the app; Windows Camera app as a fallback |
| Microphone | Live level meter, plus a 5-second recording played back |
| Headphone | Headphone output detection (Core Audio endpoints) and left/right tones |
| USB | Each real plug-in event marks one port as WORKING; the BBTech USB's own port counts |
| Wi-Fi | Adapter, radio state, connection, and an active scan for networks |
| Bluetooth | Adapter plus a device inquiry scan |
| Storage / SSD | Windows health, Windows reliability counters when available, optional HD Sentinel report |

No test passes automatically: the operator decides **PASS**, **FAIL** or **SKIP**, and panels only show what they measured. A "charger" test does not exist as a separate test; the charger check is part of Battery.

## 4. Statuses and overall result

- **Test status:** NOT TESTED · TESTING · PASS · FAIL · SKIPPED. Always shown as text, not only colour.
- **Overall** (`OverallResultCalculator`, selected tests only):
  - any FAIL gives **FAIL**;
  - every selected test PASS gives **PASS**;
  - anything else (NOT TESTED, TESTING, SKIPPED) gives **INCOMPLETE**.

In REQUIRED mode, a missing or failed required test therefore always prevents PASS.

## 5. Inspection lifecycle

| Stage | What happens |
|---|---|
| Start | Created on the first recorded result: number (1, 2, 3… per laptop), operator snapshot, test mode, selected tests, app version, hardware summary |
| Each result | Appended to the encrypted journal and flushed to disk immediately |
| Selection change | Mode and selected tests are updated on the open inspection immediately |
| **Start over** | The open inspection is closed as **ABANDONED** (kept in history), and a new session starts |
| **COMPLETE INSPECTION** | A confirmation shows the overall result, test mode, operator and any tests not completed. On confirm: final selection, results and overall are saved, a LOCAL_ONLY sync record is added, and the inspection becomes **immutable** |
| Next session | A new inspection (#N+1); earlier ones are never overwritten |

## 6. Recovery after interruption

If the app closes or crashes, the laptop loses power or the USB is pulled, the inspection remains **IN_PROGRESS** on the laptop. The next TEST on that laptop shows "Unfinished inspection found" with the operator, start time and number of saved results:

- **Resume:** reloads the saved results, test mode and selection.
- **Start new inspection:** the old one is kept as ABANDONED.

Tests cannot start until the laptop is identified and this decision is made.

## 7. When results cannot be saved

A banner explains the cause, and testing and export still work:
- the laptop reports no identifiers;
- staff chose to test without saving after an identity conflict;
- the laptop store cannot be opened.
