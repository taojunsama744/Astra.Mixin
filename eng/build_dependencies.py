"""Locate the build-only MEF reference in the release feed or the NuGet cache."""
from hashlib import sha256
import os
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
NAME = "system.composition.attributedmodel.11.0.0.nupkg"
DIGEST = "15f51620f0f4d5de543d117fb8d57943494102594ca71679a736f38eb82bddb6"


def composition_package():
    cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
    for folder in (ROOT / "packages", cache / "system.composition.attributedmodel/11.0.0"):
        candidate = folder / NAME
        if candidate.is_file():
            if sha256(candidate.read_bytes()).hexdigest() != DIGEST:
                raise ValueError(f"Unexpected SHA-256 for {candidate}")
            return candidate.resolve()
    raise FileNotFoundError(f"Restore the solution first or place {NAME} in {ROOT / 'packages'}")
