# Security policy

SvaraSaar handles private conversations, so security reports are taken seriously.

## Supported versions

Only the [latest release](https://github.com/AbbY2/SvaraSaar/releases/latest) receives security fixes.

## Reporting a vulnerability

**Please do not open a public issue for security problems.**

Report it privately through GitHub: go to the
[Security tab](https://github.com/AbbY2/SvaraSaar/security/advisories/new) and choose **Report a vulnerability**.
Include what you found, how to reproduce it, and what an attacker could do with it.

You can expect an answer within 7 days. Once a fix is released, the advisory is published and you are credited,
unless you prefer not to be.

## What counts

For example:

- Reading another user's database, keys, backups or transcripts.
- Bypassing the Windows Hello lock, the compliance audit trail or the redaction of sensitive numbers.
- Transcripts, audio or keys leaving the PC when the user has not turned on a cloud service.
- The MCP server or an AI step following instructions hidden in transcript text (prompt injection).
- Weaknesses in the team workspace encryption or the signed team rules.

Not in scope: problems that need an attacker who is already signed in to your Windows account, and the
SmartScreen warning on the unsigned download.
