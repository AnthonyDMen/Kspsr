KSPSR Launcher — Linux test build

Uses Python 3 and its Tkinter window library. If the launcher opens, you already
have what you need. If Python reports that tkinter or _tkinter is missing, install
python3-tkinter on Fedora or python3-tk on Debian or Ubuntu.
You need your own installed KSP 1.12.5.

1. Extract this launcher ZIP, then open a terminal in the extracted folder and run:
   python3 kspsr_launcher.py
2. Select the KSP installation folder containing KSP.x86_64. Choose a new KSPSR instance folder and select Create instance, or select a KSPSR instance you already made.
3. With KSP closed, use Update from GitHub. If you have the standard mod ZIP, select it under KSPSR mod ZIP and use Install / update mod. Then select Launch KSPSR.
4. For online play, enter the server URL and pilot token from your Pilot account page in Timed Challenges > Account > Online account. Review sharing and opt in for this session, then select Save and connect.

For a LAN playtest, download the LAN ZIP from the test server and use Install LAN ZIP. This installs the certificate pin for that server.

New KSPSR instances copy the base game without DLC or other mods. The KSPSR instance and its saves are separate from your original installation. Updating the mod preserves its in-game settings and account token. Close the KSPSR game before updating. This test launcher does not download KSP or automatically install third-party mods. If a later KSPSR release requires other dependencies, they need an explicit supported package format before the launcher can manage them.
