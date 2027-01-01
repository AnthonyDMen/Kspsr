# KSPSR catalog prep

Season 0 is a public test. The end date is TBD. Offline practice is open and online pilot accounts are invite-only.

The candidate metadata tracks GitHub Releases at AnthonyDMen/Kspsr. It selects only kspsr-mod.zip, installs GameData/KSPSR, targets KSP 1.12.5, and declares no additional mods. Use this as the single catalog entry. The GitHub ZIP and both launcher downloads remain available.

## Verification

- CKAN v1.36.4 installed the published v0.1.27 ZIP into a disposable KSP 1.12.5 test instance using local .ckan metadata with the same install rule. The installed DLL matched the ZIP byte for byte. CKAN then removed it successfully.
- The released ZIP matched dist/kspsr-mod.zip byte for byte.
- The NetKAN draft passed validation against CKAN's published NetKAN schema. Full NetKAN inflation against v0.1.28 requires a GitHub release asset.
- CKAN recognized the separate full Linux Steam copy as KSP 1.12.5.3190 and installed the local v0.1.28 candidate. The installed DLL matched the candidate ZIP. KSP loaded KSPSR v0.1.28 and reached the main menu. The compiled official install check accepted stock plus KSPSR and rejected both DLC and an extra mod folder.
- The local v0.1.28 candidate enforces the base-game-only rule in the official client. The matching server candidate rejects older clients at issuance and rejects first submissions for attempts issued to an older client. This takes effect when that server candidate is deployed with the new required client version.
- On Linux, the rebuilt candidate opened Timed Challenges, previewed Mun Flag limits, created a stock practice save, and entered the editor. A completed practice flight and in-game authenticated Solo and Head to Head remain to be verified. Disposable PostgreSQL checks covered the Head to Head server flow and rejection of old persisted match attempts. Verify Windows separately.

For updates, keep the GitHub asset name kspsr-mod.zip, publish a new versioned release using the existing packaging workflow, and verify that CKAN indexes the intended version and installs the expected DLL.
