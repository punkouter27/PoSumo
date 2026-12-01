# Publishing PoSumo

One command builds the signed AAB and uploads it to Play **internal testing** as a **draft**:

    .\scripts\publish.ps1

- `-DryRun` uploads to a temporary Play edit and deletes that edit instead of committing it.
- `-SkipBuild` uploads the existing `Builds\Android\PoSumo.aab`.
- Close this project in the Unity editor first, or the headless build fails on the lock.
- bundleVersionCode is auto-bumped before each build (pass `-NoBump` to keep it);
  Play rejects duplicate versionCodes, so the bump is the default.
- Store listing text/artwork lives in `%USERPROFILE%\Downloads\PlayStoreUploads`
  (`play_listing.py`), the AAB uploader is this repo's `scripts\play_publish.py`, and both
  authenticate with the service-account key at
  `%USERPROFILE%\Downloads\PoRacer-Release\play-service-account.json` (override: `POSUMO_PLAY_CREDENTIALS`).
- Rolling a draft out to testers, content rating, and data safety are manual Play Console steps.

## Naming audit

`python scripts\naming_audit.py` checks the existing project conventions. To also check
assets added since a revision, use `python scripts\naming_audit.py --added-since <revision>`.
New prefabs use PascalCase, materials use `MAT_` plus PascalCase, and VFX graphs use `VFX_`
plus PascalCase. Existing assets and detected renames are not subject to these new rules.
The workflow runs this incremental check for pushes with a previous revision.

The check cannot identify ScriptableObjects among generic `.asset` files without Unity, so
it does not yet enforce an `SO_` prefix.
