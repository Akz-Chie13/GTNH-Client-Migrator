"""Build immutable, versioned settings ZIPs from official GTNH Prism clients."""

import argparse
import hashlib
from html.parser import HTMLParser
from http.client import HTTPException, IncompleteRead
import io
import json
from pathlib import Path
import re
import stat
import sys
import tempfile
import time
from urllib.error import HTTPError
from urllib.request import HTTPRedirectHandler, Request, build_opener
import zipfile


HISTORY = "https://www.gtnewhorizons.com/version-history/"
VERSION = re.compile(r"[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}")
CLIENT = re.compile(
    r"https://downloads\.gtnewhorizons\.com/Multi_mc_downloads/"
    rf"GT_New_Horizons_({VERSION.pattern})_Java_17(?:-[0-9]{{2}})?\.zip"
)
MIN_VERSION = (2, 9, 0)
BATCH = 4
MIB = 1024 * 1024
MAX_PACK = 16 * MIB
MAX_FILE = 4 * MIB
MAX_TOTAL = 64 * MIB
MAX_ENTRIES = 4096

# Keep these in sync with PackSettings.IsSetting and OriginalConfig.
TYPES = {".cfg", ".config", ".properties", ".ini", ".json", ".toml"}
EXCLUDED = {
    "txloader", "betterquesting", "guidenh", "amazingtrophies", "thaumcraftmobaspects",
    "roguelike_dungeons", "bloodmagic", "ic2", "custommainmenu", "recipes", "scripts",
    "mods", "coremods", "nestedmods", "resources", "assets",
}
MARKERS = {
    "config/dreamcoremod.properties": "displayedModpackVersion",
    "config/gtnewhorizons/dreamcraft.cfg": "S:ModPackVersion",
}
RESERVED = re.compile(r"(?:con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]|conin\$|conout\$) *(?:\.|$)", re.I)
INVALID = re.compile(r'[\x00-\x1f<>:"\\|?*]')


def version_key(version):
    if not isinstance(version, str) or not VERSION.fullmatch(version):
        raise ValueError(f"Not a stable version: {version!r}")
    return tuple(map(int, version.split(".")))


class ReleaseLinks(HTMLParser):
    def __init__(self):
        super().__init__()
        self.clients = {}

    def handle_starttag(self, tag, attrs):
        if tag != "a":
            return
        url = dict(attrs).get("href") or ""
        match = CLIENT.fullmatch(url)
        if match:
            version = match[1]
            if self.clients.setdefault(version, url) != url:
                raise ValueError(f"Multiple Java 17+ clients found for {version}")


def discover(html):
    page = ReleaseLinks()
    page.feed(html)
    page.close()
    if not page.clients:
        raise ValueError("No official stable Prism client links found on the GTNH version page")
    return page.clients


def pending(clients, known, requested):
    if requested:
        version_key(requested)
        if requested not in clients:
            raise ValueError(f"Official stable Prism release not found: {requested}")
        return [] if requested in known else [requested]
    missing = [v for v in clients if v not in known and version_key(v) >= MIN_VERSION]
    return sorted(missing, key=version_key, reverse=True)[:BATCH]


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        raise ValueError("Unexpected redirect from official GTNH site")


def download(url, output, limit):
    if url != HISTORY and not CLIENT.fullmatch(url):
        raise ValueError("Unexpected GTNH download URL")
    request = Request(url, headers={"User-Agent": "GTNH-Client-Migrator config library/1.0"})
    for attempt in range(3):
        try:
            return receive(request, output, limit)
        except (OSError, HTTPException) as exc:
            if isinstance(exc, HTTPError):
                exc.close()
                if exc.code not in (408, 429, 500, 502, 503, 504):
                    raise
            if attempt == 2:
                raise
            # Never append a retried response to a partially received ZIP.
            output.seek(0)
            output.truncate()
            print(f"Retrying {url}: {exc}", file=sys.stderr, flush=True)
            time.sleep(2 ** (attempt + 1))


def receive(request, output, limit):
    digest = hashlib.sha256()
    total = 0
    with build_opener(NoRedirect).open(request, timeout=90) as response:
        length = int(response.headers.get("Content-Length", 0))
        if response.status != 200 or not 0 <= length <= limit:
            raise ValueError("Invalid download status or size")
        while chunk := response.read(MIB):
            total += len(chunk)
            if total > limit:
                raise ValueError("Download exceeds size limit")
            digest.update(chunk)
            output.write(chunk)
        if not total or length and total != length:
            raise IncompleteRead(b"", max(0, length - total))
    return digest.hexdigest()


def safe_parts(name):
    parts = name.split("/")
    for part in parts:
        if (not part or part.endswith((" ", ".")) or INVALID.search(part)
                or RESERVED.match(part)):
            raise ValueError(f"Invalid archive path {name!r}")
    return parts


def is_setting(path):
    path = path.lower()
    parts = path.split("/")
    return (parts[0] == "config" and path != "config/injecteddependencies.json"
            and not EXCLUDED.intersection(parts[1:-1]) and Path(path).suffix in TYPES)


def candidates(archive):
    names = set(archive.namelist())
    roots = {name[:-len("mmc-pack.json")] for name in names
             if name.split("/")[-1] == "mmc-pack.json"
             and name[:-len("mmc-pack.json")] + "instance.cfg" in names}
    if len(roots) != 1:
        raise ValueError("Expected exactly one Prism instance")
    instance = roots.pop()
    folders = [instance + f + "/" for f in (".minecraft", "minecraft")
               if any(n.startswith(instance + f + "/config/") for n in names)]
    if len(folders) != 1:
        raise ValueError("Expected one client game directory")
    game = folders[0]
    safe_parts(game[:-1])
    if any((game + marker) in names for marker in ("server.properties", "eula.txt")):
        raise ValueError("Server configuration found in client archive")
    selected = {}
    for info in archive.infolist():
        if info.is_dir() or not info.filename.startswith(game + "config/"):
            continue
        path = info.orig_filename[len(game):]
        safe_parts(path)
        if not is_setting(path):
            continue
        if stat.S_ISLNK(info.external_attr >> 16) or info.flag_bits & 1:
            raise ValueError(f"Linked or encrypted entry: {path}")
        if path.lower() in selected:
            raise ValueError(f"Duplicate path: {path}")
        selected[path.lower()] = (path, info)

    if not MARKERS.keys() <= selected.keys() or len(selected) <= len(MARKERS):
        raise ValueError("Client ZIP is missing version markers or settings")
    if len(selected) + 1 > MAX_ENTRIES:
        raise ValueError("Too many configuration files")
    return selected


def notice(version, url):
    return (
        f"GT New Horizons {version} settings, by the GT New Horizons contributors.\n"
        f"Official client: {url}\n"
        "Project: https://github.com/GTNewHorizons/GT-New-Horizons-Modpack\n"
        "License: https://github.com/GTNewHorizons/GT-New-Horizons-Modpack/blob/master/LICENSE\n"
        "CC BY-NC-SA 4.0 https://creativecommons.org/licenses/by-nc-sa/4.0/\n"
        "GTNH Client Migrator extracted the configuration subset and version markers,\n"
        "removed the instance directory prefix and repackaged the original files unchanged.\n"
        "Embedded notices and any third-party terms remain in their respective files.\n"
    ).encode()


def build_pack(client_file, version, url):
    """Select only known client settings in memory. Never extract archive paths to disk."""
    version_key(version)
    match = CLIENT.fullmatch(url)
    if not match or match[1] != version:
        raise ValueError("Client URL does not match requested version")
    data = io.BytesIO()
    credit = notice(version, url)
    total = len(credit)
    with zipfile.ZipFile(client_file) as client, zipfile.ZipFile(data, "w") as pack:
        selected = candidates(client)
        # Stable order and fixed timestamps make identical inputs reproducible.
        pack.writestr(zipfile.ZipInfo("NOTICE.txt"), credit, zipfile.ZIP_DEFLATED)
        for key, (path, info) in sorted(selected.items()):
            total += info.file_size
            if info.file_size > MAX_FILE or total > MAX_TOTAL:
                raise ValueError("Configuration size limit exceeded")
            with client.open(info) as stream:
                content = stream.read(MAX_FILE + 1)
            if len(content) != info.file_size:
                raise ValueError(f"Bad size for {path}")
            if key in MARKERS:
                field = re.escape(MARKERS[key])
                values = re.findall(rf"(?m)^[ \t]*{field}[ \t]*=([^\r\n]*)", content.decode("utf-8-sig"))
                if len(values) != 1 or values[0].strip() != version:
                    raise ValueError(f"Missing, ambiguous or incorrect version in {path}")
            pack.writestr(zipfile.ZipInfo(path), content, zipfile.ZIP_DEFLATED)
    if data.tell() > MAX_PACK:
        raise ValueError("Compressed configuration archive exceeds size limit")
    return data.getvalue()


def load_index(library):
    index = library / "index.json"
    if index.is_symlink() or (library / "packs").is_symlink():
        raise ValueError("Invalid library path")
    if not index.exists():
        return {}
    contents = json.loads(index.read_text(encoding="utf-8"))
    if contents["schema"] != 1 or not isinstance(contents["versions"], list):
        raise ValueError("Unsupported config library schema")
    known = {}
    for item in contents["versions"]:
        version, digest, size = item["version"], item["sha256"], item["size"]
        version_key(version)
        source = CLIENT.fullmatch(item["source"])
        if (not source or source[1] != version or version in known
                or not re.fullmatch("[a-f0-9]{64}", digest)
                or not re.fullmatch("[a-f0-9]{64}", item.get("sourceSha256", ""))
                or type(size) is not int or not 0 < size <= MAX_PACK):
            raise ValueError(f"Invalid library index entry for {version}")
        path = library / "packs" / (digest + ".zip")
        if (path.is_symlink() or path.stat().st_size != size
                or hashlib.sha256(path.read_bytes()).hexdigest() != digest):
            raise ValueError(f"Corrupt configuration ZIP for {version}")
        known[version] = item
    return known


def update(library, clients, requested=""):
    known = load_index(library)
    work = pending(clients, known, requested)
    if not work:
        print("No missing versions.")
        return 0
    packs = library / "packs"
    packs.mkdir(parents=True, exist_ok=True)
    failed = False
    for version in work:
        url = clients[version]
        print(f"Fetching {url}", flush=True)
        try:
            with tempfile.TemporaryFile() as client_file:
                source_hash = download(url, client_file, 2 * 1024 * MIB)
                pack = build_pack(client_file, version, url)
        except (OSError, HTTPException, ValueError, zipfile.BadZipFile, RuntimeError) as exc:
            print(f"Cannot build {version}: {exc}", file=sys.stderr)
            failed = True
            continue
        digest = hashlib.sha256(pack).hexdigest()
        path = packs / (digest + ".zip")
        if path.is_symlink():
            raise ValueError("Invalid pack path")
        if path.exists():
            # A previous interrupted run may already have completed this ZIP.
            if path.stat().st_size != len(pack) or path.read_bytes() != pack:
                raise ValueError(f"Conflicting configuration ZIP for {version}")
        else:
            with path.open("xb") as target:
                target.write(pack)
        known[version] = {"version": version, "sha256": digest, "size": len(pack),
                          "source": url, "sourceSha256": source_hash}
        print(f"Built {version}: {len(pack)} bytes, SHA-256 {digest}")

    if any(v in known for v in work):
        versions = [known[v] for v in sorted(known, key=version_key, reverse=True)]
        index = json.dumps({"schema": 1, "versions": versions}, indent=2) + "\n"
        with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=library, delete=False) as tmp:
            tmp.write(index)
        Path(tmp.name).replace(library / "index.json")
        load_index(library)
    # The CI job publishes completed versions and reports any failures for retry.
    return 3 if failed else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--library", type=Path, help="Local config-library checkout to update")
    mode.add_argument("--list", action="store_true", help="Discover releases without fetching clients")
    mode.add_argument("--check-client", type=Path, help="Exercise extraction offline with --version")
    parser.add_argument("--version", default="", help="One stable version, e.g. 2.9.0")
    args = parser.parse_args()
    if args.version:
        version_key(args.version)
    if args.check_client:
        if not args.version or not CLIENT.fullmatch(
                "https://downloads.gtnewhorizons.com/Multi_mc_downloads/" + args.check_client.name):
            parser.error("Use --version and the original Java 17+ client filename")
        data = build_pack(args.check_client, args.version,
                          "https://downloads.gtnewhorizons.com/Multi_mc_downloads/" + args.check_client.name)
        with zipfile.ZipFile(io.BytesIO(data)) as result:
            print(f"{args.version}: {len(result.namelist()) - 1} configs, {len(data)} bytes, "
                  f"SHA-256 {hashlib.sha256(data).hexdigest()}")
        return 0
    html = io.BytesIO()
    download(HISTORY, html, 4 * MIB)
    clients = discover(html.getvalue().decode("utf-8"))
    if args.list:
        for version in sorted(clients, key=version_key, reverse=True):
            print(version, clients[version])
        return 0
    return update(args.library, clients, args.version)


if __name__ == "__main__":
    sys.exit(main())
