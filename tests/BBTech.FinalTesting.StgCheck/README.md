# Final Testing check against an ITMS test website

Not part of the shipped app and not part of the solution. `Program.cs` drives the Laptop Tool's own classes
(`FinalTestingClient`, `FinalIdentity`, `FinalChecklist`, `FinalTestingWorkflow`, `FinalTestingStore`) against a real
ITMS **test** website, in two phases with the Final QC approval in between.

- The address and the key come from environment variables only (`ITMS_BASE`, `ITMS_KEY`). Since 2.16.0 nobody signs in: the two
  employees are named with `TESTER_ID`/`TESTER_NAME` and `OPER_ID`/`OPER_NAME`. The address and key are never printed.
- **2.16.0:** `Program.cs` was changed to compile against the new classes and has not been run since.
  `run-host-stg.sh` is still the 2.15 run (it sets up logins and codes the program no longer reads) and must be
  updated before it is used again.
- `run-host-stg.sh` is the run that was used on the BBTech server: it creates the temporary roles, codes and
  `ZZ-E2E-*` laptops in the staging database, runs both phases, approves in between as Final QC, removes everything
  again and compares the row counts with those before. It refuses to run against anything but the staging database.
- Never point it at a production ITMS.
