# Packaging

Ready-to-fill manifests for distributing Argus through package managers.

| Folder | Tool | Use |
| --- | --- | --- |
| `chocolatey` | Chocolatey | `choco pack` then `choco push` |
| `winget` | WinGet | `winget validate --manifest .` then submit with `wingetcreate` |

Before publishing:

1. Publish a GitHub release (tag `v2.0.0`) with `Argus.Server-2.0.0.zip`.
2. Replace `REMPLACER-PAR-LE-SHA256` with the real SHA-256 of the asset
   (written in `RELEASE.md`).
3. Bump the version in the manifests when you publish a new release.

Neither manifest is tested against a real release yet.
