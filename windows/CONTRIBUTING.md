# Contributing to Argus

Thanks for your interest!

## Reporting issues

- Describe what you expected, what happened, and how to reproduce it.
- Include the Windows version and the dashboard/agent versions.
- For security problems, please do not open a public issue; contact the author privately.

## Pull requests

- Keep changes focused: one feature or fix per pull request.
- Follow the existing style (C#, file-scoped namespaces, nullable enabled).
- Make sure `dotnet build RemoteAdmin.sln -c Release` and the integration test
  (`tests\RemoteAdmin.IntegrationTest`) pass before submitting.
- Add new commands to `RemoteAdmin.Shared\Protocol.cs` and cover them in the
  integration test when they are not destructive.

## Scope

Argus is an administration tool. Contributions that add covert surveillance
(keyloggers, credential theft, hidden persistence tricks) are out of scope and
will be rejected.
