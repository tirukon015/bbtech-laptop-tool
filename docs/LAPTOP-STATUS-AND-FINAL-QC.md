# Laptop status, QC approvals, Final QC and hardware changes (2.4.0)

The Hub keeps one record per laptop and works out its status from the records it holds. Nobody types a status and
the Hub does not trust a status claimed by a USB.

## Status

| Status | Meaning |
|---|---|
| Received | Seen by a USB; no departmental work yet |
| Hardware in progress / rework | The latest Hardware inspection is incomplete / failed |
| Waiting for Software and QC | Hardware passed; no QC decision yet |
| QC in progress / QC rework | No clear decision yet / the latest decision is FAIL |
| Waiting for Final QC | Departmental QC passed |
| Final QC rework | The latest Final QC failed |
| Recheck after hardware change | A hardware change was approved after the QC decision |
| Hardware change awaiting approval | A recorded change has no second-person approval yet |
| Ready for sale | Final QC passed and nothing changed since |

Rules: General Testing never counts. Departments may work in any order; a QC decision without a Hardware
inspection is shown as it is. An approved hardware change makes the QC decision and Final QC made before it stop
counting. Software work is recorded together with the QC decision (one Software/QC inspection), so it has no status
of its own.

Pages: **Laptop status** (counts and list, also on the Overview), each **laptop's page** (status, latest result per
stage, whole history including sendings to ITMS).

## QC approvals

Only a QC approver may record a Departmental QC PASS. Mark approvers on **QC approvals**. While nobody is marked,
the employees registered in a department whose work is QC are the approvers. USBs receive the list at their next
sync and refuse a QC PASS by anyone else, with no override; QC FAIL stays open to everyone.

The Hub judges every QC decision again when it arrives and shows a PASS by a non-approver as "Not an approver:
review this laptop". The name is chosen on the USB and is **not verified** by a password or PIN (PIN is deferred).

## E-commerce Final QC

The last check before sale: Physical condition, Display, Keyboard and touchpad, Charger, Accessories, Windows,
Software, Customer setup (the eight items of the 1.5.0 final check). It is recorded in the Hub
(**E-commerce Final QC**, or *Record Final QC* on the laptop's page).

- Possible only when Departmental QC passed and still counts.
- Done by a **different employee** than the one who made the QC decision; that employee is not offered.
- The result is worked out: any failed item makes it FAIL, and a failed item needs a note.
- A failed check means rework and then a new Final QC. Checks are never edited.

The final check inside the desktop program (E-Commerce department screen) still exists and still saves on the
laptop; it is not yet sent to the Hub. The Hub's Final QC is the one that counts for "Ready for sale".

## Hardware changes with second-person approval

On a laptop's page, **Record a hardware change**: part, what changed, reason, old and new part, who changed it.
Another administrator approves or rejects it on **Change approvals**.

- The account that recorded a change can never approve or reject it; the attempt is refused and audited.
- One account counts once. One rejection ends it. One to three approvals can be required (Super Admin).
- "Mark as reviewed" in Hardware history is a note that someone looked. It is not an approval.

## Database (migrations 018 and 019)

Both are additive: new columns with defaults, new tables, one view. No existing row, column or constraint is
changed. Each file's header lists the statements that undo it.

| Migration | Adds |
|---|---|
| 018 | `usb_devices.itms_submit` and who/when/why; `integrations`; `itms_submissions`; setting `itms.permission_hours` |
| 019 | `users.qc_approver`; `inspections.qc_authorized`; `final_qc_checks`; `material_changes`; `material_change_approvals`; setting `change.required_approvals`; view `laptop_work_status` |

Checked on a database at the 2.3.1 level with rows in it: every row kept, every USB's permission off, status
derived. Not run on the production database.

## Inspections and departments (2.4.2)

A laptop is the master asset. An **inspection** is one pass through the departments. A laptop's first inspection
starts with its first result; **Save as new inspection** in the tool starts the next one (for example for a laptop
returned by a customer). From then on only records made after that start decide the status and the department
states. Earlier inspections and all their records stay stored, unchanged, and are listed on the laptop's page and
in the tool's History.

Each department has its own state, on the laptop's page, in **Laptop status** and in the **Departments** table:

| State | Meaning |
|---|---|
| Pending | Nothing saved for this department in the latest inspection |
| In progress | Saved incomplete, or a QC PASS that does not count (not a QC approver, or a part was changed after it) |
| Completed | Hardware or Software: saved with every required test passed. QC: QC PASS by a QC approver. E-Commerce: delivery check or Final QC passed |
| Failed: rework | A test failed, QC FAIL, delivery hold or Final QC failed |

- Software without a save of its own is completed by the QC PASS, because QC PASS is only possible when every
  required Software test passed. This also covers inspections made before 2.4.2.
- E-Commerce takes the later of the delivery check recorded in the tool and the Final QC entered in the Hub, and
  only after the QC decision. **Ready for sale** still needs the Hub's Final QC.
- "All departments" is Completed when Hardware, Software and QC are completed, Failed when one of them failed.
- The Hub counts only work that was saved and synced. General Testing never counts.
- The undo statements are at the top of migration 020.

