# macOS Keychain for the AI API key

Status: implemented, awaiting macOS verification
Scope: `KeychainAiKeyStore`, `MacSecurityBackend`, `AiKeyStores.CreateForProject`,
`TraceExplorerViewModel.ShowAiSettingsAsync`.

## Problem

Since v2.33 the key lived in an owner-only `0600` file outside the project. That protects the
key from other OS users but not from anything running as the same user, and it leaves a
readable secret in the profile directory of a macOS machine — the platform has a credential
store, so a desktop app should use it.

## Design

The chain keeps its shape: `POLYPANE_AI_KEY` → per-user store → legacy plain-text file.

| Platform | Per-user store |
| --- | --- |
| Windows | DPAPI `CurrentUser` blob (unchanged) |
| macOS | Login keychain, `kSecClassGenericPassword`, `kSecAttrService = PolyPane`, `kSecAttrAccount = <absolute project path>` |
| Linux | `0600` file (unchanged; no Secret Service port yet) |

`KeychainAiKeyStore` owns the behaviour, `MacSecurityBackend` owns the platform calls, and
`IAiSecretBackend` is the seam that lets the behaviour be tested on Linux with a fake backend.

### Why P/Invoke and not the `security` CLI

`security add-generic-password -w <secret>` passes the secret as a command-line argument, which
appears in the process table of the same machine. The feature exists to stop leaking the key,
so it cannot leak it on write. The backend calls `SecItemAdd` / `SecItemCopyMatching` /
`SecItemUpdate` / `SecItemDelete` through `Security.framework` instead, with
`CFDictionary`/`CFData` built via `CoreFoundation`.

### Migration

The first read with an empty keychain migrates: read the `0600` file, write the keychain item,
then delete every legacy store's copy — including the plain-text `ai-key` file that releases
before v2.33 wrote. Upgrading therefore *removes* the plaintext secret instead of leaving it
behind. Subsequent reads hit only the keychain.

### Locked keychain

`errSecInteractionNotAllowed (-25308)` is a normal state (locked screen, denied prompt):

- **Read** falls back to the legacy file for that session and sets `MigrationWarning`. The user is
  never locked out. The warning is surfaced in the AI panel next to the status line
  (`AiStorageWarning`), because `AiKeyStores.GetStorageWarning` can reach through
  `LayeredAiKeyStore` to the keychain store that produced it.
- **Write** throws `KeychainException` (an `InvalidOperationException`), and the settings dialog
  reports `The endpoint was saved, but the API key was not: …`. A keychain write must never look
  like it worked while the old key keeps being used.

The item is created with the system default accessibility (`kSecAttrAccessibleWhenUnlocked`);
AI calls are user-initiated, so a locked screen is allowed to fail with the message above.

## Boundaries

- Linux stays on the `0600` file; a Secret Service port is a separate change.
- `ai.json` still carries only `provider` / `baseUrl` / `model`; the key never enters the project,
  logs, audit entries or exports.

## Key scopes

The store answers for three slots, chosen explicitly in the dialog:

| Scope | Where | When |
| --- | --- | --- |
| Project (default) | Project entry / keychain account = absolute path | Unchanged behaviour |
| Shared | Reserved slot `*` in the same store | `Use this key for all projects` |
| Session | `SessionAiKeyStore`, a static in-memory map | `Don't save this key (this session only)` |

Resolution: `POLYPANE_AI_KEY` → session → project slot → shared slot → legacy file. A project key
always beats a shared key, and a session key shadows both for the life of the process while
leaving stored keys untouched (so the next launch falls back to what was persisted, which is what
"don't save *this* key" means).

The two choices are mutually exclusive in the UI: the shared checkbox is disabled while the
session box is ticked, and ticking either clears the other. `IAiKeyScopeStore` is the seam;
`EncryptedAiKeyStore` and `KeychainAiKeyStore` implement it, `LayeredAiKeyStore` forwards scoped
writes to its writer, and `SessionAiKeyStore` only accepts the session scope so a caller cannot
mistake an in-memory write for a persisted one.

Because the session map is static, `SessionAiKeyStore.Clear()` exists for tests and for any
explicit "forget this session" action later.

## Windows ACL

`ai-key.dpapi` is DPAPI ciphertext, but the file used to inherit the `%LOCALAPPDATA%` ACL. After
each atomic write on Windows the descriptor is now protected (`SetAccessRuleProtection(true,
false)`) with a single ACE for the current user. Failure is swallowed on purpose: the payload is
already encrypted, and a stricter ACL must never cost the user their key.

## Half-configured projects

A stored endpoint with no key answers every request with a 401, which reads like a broken model
rather than a missing credential. `NeedsAiKey` now gates the AI entry points: draft, review and
chat all run `EnsureAiConfiguredAsync` first, which opens the settings dialog and says
`No API key is stored yet.` A loopback endpoint is exempt, because a local model server
legitimately runs without credentials, and so is a project with no configuration at all (that
path already prompted).

This matters more since the session scope landed: after a restart the in-memory key is gone,
which is exactly the half-configured state.

## Verification

- 737 tests green (Core 651, App 86, 1 platform-skipped), 0 warnings.
- New Core tests (10) run on Linux against the fake backend: add/read round-trip, duplicate
  write becomes `SecItemUpdate`, delete, migration deletes the `0600` file, migration also clears
  the plain-text legacy file, locked read falls back and keeps the file, locked write throws with
  status `-25308` and leaves the old key readable, saving clears the legacy file, per-project
  isolation, and the status text names the platform mechanism.
- Scope tests (11): shared key answers for a project without its own, project key wins, removing
  a project key keeps the shared one, session keys never create the file, session keys are per
  project, `Clear()` drops them, both stores refuse the wrong scope, a session key shadows the
  stored one without deleting it, the chain reports the shared scope, and the keychain store
  honours the shared slot with a single entry.
- Dialog tests (5 more): default project scope, the two checkboxes clearing each other, session
  scope requiring a typed key, and reopening on the stored scope.
- Half-configured handling: a stored endpoint without a key opens the dialog from the chat entry
  point and leaves the conversation empty; a blocked keychain upgrade sets `AiStorageWarning`
  through a layered chain and keeps the legacy file.
- The demo transcript that drove this design is at `artifacts/keychain-demo/transcript.txt`.
- `AiSettingsDialog.axaml` gained two checkboxes plus a hint line; per AGENTS.md that change needs
  real-display evidence before a release and does not have it yet.

### Warning line: measured geometry

Rendered through Skia in the headless harness (`UseHeadlessDrawing = false`), 1500×900 window,
`TraceExplorerView` with the AI drawer open:

| | Empty warning | Warning set |
| --- | --- | --- |
| `AiStorageWarningText.IsVisible` | false | true |
| warning bounds | 0×0 at (0,0) | 433×28 at y+20 below the status line |
| wrapped lines | — | 2 (433 px wide, 10 px font) |
| `AiStatusText` bounds | 433×14 at y=255 | 433×14 at y=255 (unchanged) |
| parent stack height | 544 | 544 (unchanged) |

So an absent warning has a zero footprint, and a present one takes 28 px inside the existing
content area without moving the status line or growing the drawer. Evidence:
`artifacts/ui-probe/ai-panel-baseline.png`, `artifacts/ui-probe/ai-panel-warning.png`,
`artifacts/ui-probe/ai-panel-warning-zoom.png`.

Real-display check (2027-01-01, run by the maintainer on desktop hardware): the warning line sits
below the status line with no overlap, wraps as measured, and stays inside the drawer. The overlap
seen in the harness capture was a stale-frame artifact of that pipeline, as the measurements
suggested.

**Colour is the one thing the harness could not check.** Both `MutedTextBrush` and `ErrorBrush`
resolve to black inside it (theme dictionaries are not applied), so its screenshot shows the text
in the default foreground. The colour rests on `ErrorBrush` being defined in both themes in
`App.axaml` (`#C42B1C` light, `#FF99A4` dark) and already used by other error labels in
`MainWindow.axaml`.

## Open item: macOS checklist

The P/Invoke layer cannot execute on the build machine, so it is unverified until someone runs
it on a Mac. In order:

1. Configure AI with a key → no Keychain prompt (the app owns the item it creates).
2. Quit and relaunch → the key is still there, no retyping.
3. `security find-generic-password -s PolyPane` lists one item per project, plus a `*` item only
   if the shared scope was used; the `0600` file under the app data directory is gone.
4. Tick `Use this key for all projects`, save, then open one project without a key → it works.
5. Tick `Don't save this key`, save, then relaunch → the typed key is gone and the previously
   stored key (if any) answers again; `security find-generic-password` gained no entry.
6. Lock the screen, then run an AI action → the dialog or status reports the keychain error
   rather than crashing.
7. Upgrade path: with a key in an old `0600` file, launch → status text still works, the file
   disappears after the first read.
8. Change the key → the second write updates the item (`SecItemUpdate`), not a duplicate.
9. Delete the key → the item disappears, `ai.json` remains.
10. On Windows, check `icacls %LOCALAPPDATA%\PolyPane\secrets\ai-key.dpapi` after saving → only
    the current user has an entry, inheritance is disabled.

Because release packages are ad-hoc signed on Linux, step 2 also has to confirm that a signature
change (rebuild) does not invalidate the item. If it does, the key is re-read from scratch and
the dialog asks once more — that is the failure mode to confirm, not a data loss.
