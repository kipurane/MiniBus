"""Private credential for the reusable, local Billing Compose stack."""
import os
from pathlib import Path
import secrets
import tempfile


def local_password(directory=Path(__file__).resolve().parents[1] / "artifacts"):
    if os.environ.get("MSSQL_SA_PASSWORD"):
        return os.environ["MSSQL_SA_PASSWORD"]

    if os.name == "nt":
        # The POSIX private-file check below cannot establish Windows ACLs.
        raise SystemExit("Set MSSQL_SA_PASSWORD for shared Billing on Windows or use --isolated.")

    directory.mkdir(exist_ok=True)
    path = directory / ".billing-password"
    if not path.exists():
        with tempfile.NamedTemporaryFile(mode="w", dir=directory) as temp:
            temp.write("Mb1!" + secrets.token_hex(24))
            temp.flush()
            try:
                os.link(temp.name, path)
            except FileExistsError:
                pass
    if path.is_symlink() or path.stat().st_mode & 0o077:
        raise SystemExit("Local Billing credential must be a private file.")
    return path.read_text()


if __name__ == "__main__":
    # The sample script consumes the file directly. Never print the password.
    local_password()
