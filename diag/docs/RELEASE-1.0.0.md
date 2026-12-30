# BBTECH DIAG 1.0.0 (release candidate, 2026-12-30)

First version: website, Mac agent, ITMS sending. See [COMPATIBILITY.md](COMPATIBILITY.md) for every function.

**Known limits**

* Not yet tried on a physical Mac, and the agent is not signed: see [TESTING.md](TESTING.md) and [DEPLOYMENT.md](DEPLOYMENT.md).
* Final Testing, selling and shipping stay in the Windows tool.
* Photos are not sent to ITMS.
* Private windows do not work: they cannot receive the agent's report.
* Safari may remove website data after seven days without a visit. Send inspections the same day.
* A web page cannot see the fn, Touch ID and media keys, or whether Wi-Fi or a cable is used. The inspector checks these.
* Keep the browser open until an inspection shows "In ITMS"; sending does not go on when it is closed. It continues at the next visit.
