"""Package the Release build for the KSPSR GitHub release."""

from pathlib import Path
import re
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "src/Kspsr.KspMod"
PLUGIN = PROJECT / "bin/Release/net472/KSPSR.dll"
ARCHIVE = ROOT / "dist/kspsr-mod.zip"


def main():
    version = ET.parse(PROJECT / "Kspsr.KspMod.csproj").findtext("./PropertyGroup/Version")
    if version is None or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
        raise SystemExit("Set a numeric release version in Kspsr.KspMod.csproj.")
    dll = PLUGIN.read_bytes()
    if not re.search(re.escape(version.encode()) + rb"\+[0-9a-f]{40}", dll):
        raise SystemExit("Build KSPSR.dll in Release with the current project version first.")
    entries = {
        "LICENSE": (ROOT / "LICENSE").read_bytes(),
        "README.txt": (ROOT / "scripts/mod-install.txt").read_bytes(),
        "VERSION.txt": f"{version}\n".encode(),
        "GameData/KSPSR/Plugins/KSPSR.dll": dll,
    }
    ARCHIVE.parent.mkdir(exist_ok=True)
    with ZipFile(ARCHIVE, "w") as archive:
        for name, content in entries.items():
            member = ZipInfo(name)
            member.external_attr = 0o100644 << 16
            archive.writestr(member, content, compress_type=ZIP_DEFLATED)
    print(f"Packaged KSPSR v{version} at {ARCHIVE.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
