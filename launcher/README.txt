KSPSR Launcher — Linux test build

Requires Python 3 with Tk (on Fedora: python3 and python3-tkinter) and your own installed KSP 1.12.5. The game is not included.

1. Download the KSPSR mod ZIP from your server's website.
2. Extract this launcher ZIP, then open a terminal in the extracted folder and run:
   python3 kspsr_launcher.py
3. Select your existing KSP installation, choose a new KSPSR instance folder, and select Create instance. This copies the stock game and installed stock expansions; it does not copy your saved games or other GameData mods.
4. For a LAN server, select the ZIP from its Get the mod page and choose Install LAN ZIP. This installs the certificate pin for that server. For a public server, use Update from GitHub or install the standard mod ZIP. Then select Launch KSPSR.
5. For online play, configure your server URL and pilot token in the in-game KSPSR Settings.

The KSPSR instance and its saves are separate from your original installation. Updating the mod preserves its in-game settings and account token. Close the KSPSR game before updating. This test launcher does not download KSP or automatically install third-party mods. If a later KSPSR release requires other dependencies, they need an explicit supported package format before the launcher can manage them.
