# Inspection Hub 2.15.1

Hub only. The Laptop Tool is unchanged. No database migration.

## Google sign-in without a password step

A Google account is connected by itself the first time it is used, when the address Google has verified is the confirmed
email address of an active administrator account. Before, every administrator had to sign in with the password once and
press Connect Google.

Unchanged: Google never creates an account and never gives a role. An address that is only waiting to be confirmed, an
account that is switched off and an account that already has another Google account are refused as before. The connection
is written to the audit log (`GOOGLE_LINKED`, detail `EMAIL_MATCH`) and the account gets the usual notice by email.

## Delete an ITMS API connection

Every card under **ITMS API Connections**, and the connection's own page, has **Delete**. It asks first, erases the API key
and takes the connection out of the list; the record of laptops sent to it is kept.

It is refused while a USB that is in use sends to the connection: give that USB another ITMS website, or no permission,
first. Retired USBs no longer prevent it; they are released from the connection, with an entry in their history.

## Layout

Connection cards line up: the same rows at the same height in every card, the buttons on one line at the bottom, and a
production card no longer sits lower than its neighbours.
