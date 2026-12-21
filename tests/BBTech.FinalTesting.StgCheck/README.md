# Final Testing check against an ITMS test website

Not part of the shipped app and not part of the solution. `Program.cs` drives the Laptop Tool's own classes
(`FinalTestingClient`, `FinalIdentity`, `FinalChecklist`, `FinalTestingWorkflow`, `FinalTestingStore`) against a real
ITMS **test** website, in two phases with the Final QC approval in between.

- The address and the key come from environment variables only (`ITMS_BASE`, `ITMS_KEY`); logins and codes of the
  temporary test accounts too. Nothing of them is printed or written.
- `run-host-stg.sh` is the run that was used on the BBTech server: it creates the temporary roles, codes and
  `ZZ-E2E-*` laptops in the staging database, runs both phases, approves in between as Final QC, removes everything
  again and compares the row counts with those before. It refuses to run against anything but the staging database.
- Never point it at a production ITMS.
