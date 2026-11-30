# KSPSR

KSPSR is a Kerbal Space Program 1 mod for timed challenges. It supports offline practice and online server-connected runs. KSP is not included.

## Build

The mod targets .NET Framework 4.7.2. Set `KSP_MANAGED_PATH` to your own KSP 1.12.5 `KSP_Data/Managed` folder, then build `src/Kspsr.KspMod/Kspsr.KspMod.csproj` with a compatible .NET SDK. Game assemblies are local references and are not redistributed.

The Linux launcher requires Python 3 with Tk. Open `launcher/kspsr_launcher.py` to create a separate local game instance and install a KSPSR mod ZIP. Online runs require a separately hosted KSPSR server and pilot token.

This is a development build. Server checks evaluate submitted observations; they do not independently verify game physics or prove the client is unmodified.

## Test releases

The `dist/` ZIPs are published to a versioned GitHub Release by the repository workflow when either ZIP changes on `main`. Build the mod against your local KSP assemblies and package only the KSPSR DLL as `dist/kspsr-mod.zip`; package the launcher script and its README as `dist/kspsr-launcher-linux.zip`. Never add KSP game files, account tokens, saves, or server certificates. The launcher uses GitHub's latest release and checks its SHA-256 asset digest before installing.
