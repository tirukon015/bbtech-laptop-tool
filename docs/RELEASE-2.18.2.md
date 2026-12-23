# Release 2.18.2: delete an employee

## Inspection Hub

**Employee Activity → Employees** now has **Delete** next to Disable.

| | Disable | Delete |
|---|---|---|
| Offered for new inspections in the Laptop Tool | No | No |
| Shown in the Employees list | Yes, as Disabled | No |
| Can be switched back on | Yes (Enable) | No |
| Can sign in to the Hub | No | No, and password, Google link and email address are removed |
| Past inspections, history, audit log | Kept | Kept, with the person's name |

- The Hub asks before deleting and says that it cannot be undone.
- The employee's sessions end at once; open invitation or reset links stop working.
- The email address and the Google account become free for a new account. The employee ID is never given to
  somebody else.
- **What is not erased:** the work the person did. Inspections and reports refer to the employee who made them,
  so the record itself is kept, marked as deleted and hidden everywhere (`users.deleted_at`, which the Hub has
  had since its first version). An entry `EMPLOYEE_DELETED` goes to Activity History with who did it.
- **Refused:** deleting yourself (the button is not on your own row); deleting the last Super Admin who can sign
  in; an administrator who is not a Super Admin deleting a Super Admin; changing or enabling a deleted employee.
- The Laptop Tool drops the name at its next sync.

No database migration. Code: `StaffDirectoryStore.DeleteEmployeeAsync` in `server/BBTech.Api/HubActivation.cs`,
route `POST /dashboard/employees/{id}/delete`.

## Laptop Tool

No change to the program. The version number is 2.18.2 so that the tool and the Hub carry the same number.

## Tests

`AuthTests.AnEmployeeIsDeletedForGood_AndTheirPastWorkStays`, and in a browser on a fresh database: the button,
the question, the result, at desktop and phone width.

## Not tested

- A real Laptop Tool syncing after a deletion (the name list it receives already leaves out deleted employees).
