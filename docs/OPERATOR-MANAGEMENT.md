# Employees and departments

> **Version 2.0:** every employee may do General Testing and any department's work (the department is context,
> not permission); since 2.2.0 the Hub generates the employee ID (BBE-0001, …) and it is not edited; history follows a permanent reference; departments
> can run a Hub-published CHECKLIST. See [ADMIN-GUIDE.md](ADMIN-GUIDE.md) and DECISIONS D33–D34.

Since platform 1.8 every employee, department and department assignment is registered **only by an administrator
in the bbtech Inspection Hub**. The desktop app never creates, edits or asks employees to register.

Source: Hub `HubActivation.cs` (`StaffDirectoryStore`), pages **Departments** and **Employees**; Core
`Records/StaffDirectory.cs` (`StaffDirectory`, `FinishAttribution`); desktop `UI/Views/StartViews.cs`.

## Departments (Hub → Departments)

| Field | Notes |
|---|---|
| Code | Fixed once created (records refer to it) |
| Name | Shown on "Choose your department" |
| Workflow | HARDWARE, SOFTWARE, QC or ECOMMERCE: the screens the department opens |
| Order, Active | Inactive departments are not offered; history keeps them |

"Delivery" from older versions was a lifecycle stage, not a department; migration 011 makes it inactive.

## Employees (Hub → Employees)

Register with **name, role, status and departments** (optional checkboxes). The Hub generates the **employee ID**
(`BBE-0001`, `BBE-0002`, … from a database sequence, so two administrators registering at the same moment never get
the same ID; an ID already used by hand is skipped) and shows it in the confirmation. The ID is shown read-only when
editing; the internal reference (`user_id`) never changes, so history always follows the employee. Employees
registered before 2.2.0 keep their IDs. **Disable** removes the employee
from new inspections at the USB's next sync; inspections already made keep the sealed name. Every change is audited.

## Delivery to the USB

The Hub publishes active departments and active employees as one document (`bbtech-staff-directory/1`) with its
SHA-256. Each heartbeat returns the hash; the USB downloads `/v2/directory` only when it changed and accepts it only
if the hash matches. A copy that does not match is refused (`DIRECTORY_REJECTED` reported to the Hub) and the
previous list stays in use.

## Session and attribution

- Start: the app asks only for the department. The session stands for the department (id `dept:<code>`) with its
  workflow's permissions and no administrator rights; it lasts at most 12 hours and ends after each saved inspection.
- Finish Inspection: "Who performed this inspection?" from the directory. If the employee is not registered in the
  inspection department: **Go Back** / **Proceed Anyway**; proceeding is the acknowledged override.
- The sealed record's `operator` section stores separately: `department` + `department_code` (the inspection
  department), `employee_id` + `name` (the performer), `expected_department` (the performer's registered
  departments), `department_mismatch`, `mismatch_override`, `mismatch_reason`, `attributed_at`, and
  `identity_assurance = selected_at_finish` (attribution, not authentication). Older records keep `self_selected`
  and are unchanged.
- The Hub stores `department` (inspection department, used for department analytics), `operator_name` /
  `operator_employee_id` (performer, used for operator analytics), `performer_department`, `department_mismatch`
  and `department_override`. Neither overwrites the other.
