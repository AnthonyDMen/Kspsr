# KSPSR

KSPSR is a Kerbal Space Program 1 mod for timed challenges. Plant a flag on the Mun, dock with a target in Kerbin orbit, or fly a stock plane to a seeded finish area on Kerbin. Practice offline, run an official Solo attempt, or race another pilot in Head to Head on the same seed. You need your own copy of KSP.

[Official website and leaderboards](https://kspsr.com/) · [About, showcase, and updates](https://kspsr.com/about.html) · [Install guide](https://kspsr.com/download.html)

Season 0 is a public test with no scheduled end date (TBD). Pilot accounts are invite-only. Join the [KSPSR Discord](https://discord.gg/5pmZSAfqST) and ask for an invite in **#general**. Offline practice is open to everyone.

## Downloads

Use the manual ZIP from the [latest GitHub release](https://github.com/AnthonyDMen/Kspsr/releases/latest). A CKAN listing is in preparation. The optional launchers can set up a separate copy of KSP for KSPSR.

- [Manual mod ZIP](https://github.com/AnthonyDMen/Kspsr/releases/latest/download/kspsr-mod.zip). Extract it and copy `GameData/KSPSR` into a clean KSP 1.12.5 game’s `GameData` folder. Launch that copy of KSP and select **Timed Challenges** below **Start Game**.
- **CKAN (pending catalog listing):** Use **File → Manage game instances → New game instance → Clone Instance** with a clean KSP 1.12.5 installation. Use a full copy of the base game without DLC, leave stock file sharing disabled, and install only KSPSR into the new instance when the listing is available. Keep the original instance for your other mods.
- [Linux launcher](https://github.com/AnthonyDMen/Kspsr/releases/latest/download/kspsr-launcher-linux.zip) requires Python 3 with Tk.
- [Windows launcher](https://github.com/AnthonyDMen/Kspsr/releases/latest/download/kspsr-launcher-windows.zip) includes a standalone executable.

Open **Timed Challenges** from the main menu or Space Center. Select a challenge, then **Preview Practice Limits** to see the seeded build limits before starting. For official runs and Head to Head, connect your pilot token in **Account**. Offline Practice displays the last connected pilot name while the account is saved. Forgetting the account restores the local pilot name.

In **Leaderboard**, select a challenge and choose **My Runs** to combine practice finishes for your local pilot label with saved results for your account and its ranked finishes. The server returns up to three finishes per pilot in the fastest 100. A matching run ID appears once with the ranked time. **Local Archive** lists all pilots saved on this installation. Dates use the computer’s local time.

Official solo runs require the Steam build of KSP 1.12.5.3190 on Windows or Linux with KSPSR as the only mod. Official runs use base-game parts only. DLC must be absent from the KSPSR instance. Head to Head uses a separate integrity baseline for each platform. Both platforms support offline practice.

During a run, **Download run data** saves a JSON snapshot in `KSPSR Run Exports` inside the KSP folder. **Stop and download run data** exports and exits the attempt. For an active head-to-head round, choose the forfeit-and-download option in the forfeit confirmation. After a finish, **Download completed run data** saves a copy while normal online submission continues. The web leaderboard shows each pilot’s three fastest official solo finishes per challenge. Use the challenge screen to choose whether to save finishes automatically to **Local Archive** on this computer, or save an individual finish from the results screen. Exports include run IDs, seed, timing, and available evidence. The game and account tokens stay private.

## Privacy and account safety

Starting with v0.1.30 each KSP session starts offline, including upgrades with a saved account. In **Account → Online account**, verify the server URL, enter your token, review the notice and check the consent box before **Save and Connect**. Testing latency requests server readiness. The server returns the pilot identity, rules, challenges, seeds, standings, match state, acknowledgments and verification decisions. Reconnecting may retry cancellations for that server.

The shield in the Space Center AppLauncher opens **Account**. Select **Stop sharing and switch offline** to end network activity. Doing so during a run can interrupt scoring. Previously sent data remains on the server. To request a private copy or removal, sign in to the [Pilot account](https://kspsr.com/account.html) and use **Send report**. For other servers, contact the operator of that server. Never include a password or token in a request.

Offline practice needs no account. Connecting sends your pilot token to the server you select. Check the address before pasting it. The public server is https://kspsr.com. While connected, the mod reports online presence. Official play sends game and mod version information, selected file fingerprints, craft measurements, timing and progress checkpoints. Pilot names and accepted results can appear publicly. See [what KSPSR shares](https://kspsr.com/about.html#data-and-privacy).

Keep GameData/KSPSR/PluginData private. The saved token uses Windows account encryption or an owner-only file on Linux. On shared computers, choose **Disconnect and forget this account** and revoke the token on the website. Local Archive is shared by pilots using the same installation. Review run exports before sharing them.

## Build

The mod targets .NET Framework 4.7.2. Set `KSP_MANAGED_PATH` to your own KSP 1.12.5 `KSP_Data/Managed` folder, then build `src/Kspsr.KspMod/Kspsr.KspMod.csproj` with a compatible .NET SDK. Game assemblies are local references and are not redistributed.

The Linux launcher requires Python 3 with Tk. Open `launcher/kspsr_launcher.py` to create a separate local game instance and install a KSPSR mod ZIP. Online runs require a separately hosted KSPSR server and pilot token.

This is a development build. Server checks evaluate submitted observations; they do not independently verify game physics or prove the client is unmodified.

## Packaging

Set the release number in `src/Kspsr.KspMod/Kspsr.KspMod.csproj`. Build with `-c Release` against your local KSP assemblies, then run `python3 scripts/package_mod.py`. The release uses the same number in the GitHub tag, the ZIP's `VERSION.txt`, and the Timed Challenges footer.

The release workflow publishes the mod ZIP and both launchers. Package the Linux launcher script and its README in `dist/kspsr-launcher-linux.zip`. GitHub Actions tests, builds, and packages the Windows launcher. **Update from GitHub** verifies the GitHub SHA-256 digest before installing the mod ZIP.

## License

KSPSR’s original code and documentation are available under the [MIT License](LICENSE). Kerbal Space Program, its assets, and third-party software retain their own terms.
