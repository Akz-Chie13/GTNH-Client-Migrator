"""Offline tests for the GTNH settings publisher."""

import hashlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import config_library as lib


def source(version):
    return f"https://downloads.gtnewhorizons.com/Multi_mc_downloads/GT_New_Horizons_{version}_Java_17-26.zip"


def client(version="2.9.0", extra=None):
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as z:
        z.writestr("GTNH/mmc-pack.json", "{}")
        z.writestr("GTNH/instance.cfg", "name=GTNH")
        files = {
            "config/DreamCoreMod.properties": f"displayedModpackVersion={version}\n",
            "config/GTNewHorizons/dreamcraft.cfg": f"general {{\n S:ModPackVersion={version}\n}}\n",
            "config/NEI/client.cfg": b"\xef\xbb\xbf# retain comments\r\nenabled=true",
            "config/a.json": "{}",
            "config/a.toml": "[ui]",
            "config/a.ini": "[ui]",
            "config/a.config": "A=1",
            "config/settings.properties": "k=v",
            "config/injectedDependencies.json": "{}",
            "config/mods/extra.cfg": "k=v",
            "config/other/TXloader/data.json": "{}",
            "config/quests/script.zs": "ignored",
            "config/plugin.jar": "ignored",
            "mods/core.jar": "ignored",
            "saves/World/level.dat": "ignored",
            "options.txt": "ignored",
        }
        files.update(extra or {})
        for name, contents in files.items():
            if contents is not None:
                z.writestr("GTNH/.minecraft/" + name, contents)
    data.seek(0)
    return data


def pack(**kwargs):
    return lib.build_pack(client(**kwargs), "2.9.0", source("2.9.0"))


def download(url, stream, limit):
    version = lib.CLIENT.fullmatch(url)[1]
    content = client(version).getvalue()
    stream.write(content)
    return hashlib.sha256(content).hexdigest()


class ConfigLibraryTests(unittest.TestCase):
    def test_network_retry_discards_partial_download(self):
        output = io.BytesIO()

        def receive(request, stream, limit):
            if not stream.tell() and attempt.call_count == 1:
                stream.write(b"truncated")
                raise lib.IncompleteRead(b"", 3)
            stream.write(b"ok")
            return "complete"

        with patch.object(lib, "receive", side_effect=receive) as attempt, patch.object(lib.time, "sleep"):
            self.assertEqual(lib.download(lib.HISTORY, output, lib.MIB), "complete")
            self.assertEqual(attempt.call_count, 2)
            self.assertEqual(output.getvalue(), b"ok")
            attempt.reset_mock()
            attempt.side_effect = lib.HTTPError(lib.HISTORY, 404, "missing", {}, None)
            with self.assertRaises(lib.HTTPError):
                lib.download(lib.HISTORY, output, lib.MIB)
            self.assertEqual(attempt.call_count, 1)

    def test_interrupted_index_publication_and_provenance(self):
        clients = {"2.9.0": source("2.9.0")}
        with tempfile.TemporaryDirectory() as folder, patch.object(lib, "download", side_effect=download):
            output = Path(folder)
            self.assertEqual(lib.update(output, clients), 0)
            index = output / "index.json"
            contents = json.loads(index.read_bytes())
            index.unlink()
            self.assertEqual(lib.update(output, clients), 0)
            self.assertEqual(len(list((output / "packs").glob("*.zip"))), 1)
            contents["versions"][0]["sourceSha256"] = "invalid"
            index.write_text(json.dumps(contents), encoding="utf-8")
            with self.assertRaises(ValueError):
                lib.load_index(output)

    def test_discovery_limits_hosts_paths_and_java(self):
        url = source("2.9.1")
        links = [url, url.replace("17-26", "8"), url.replace("Java", "Server_Java"),
                 url.replace("2.9.1", "2.9.1-RC-1"), url.replace("https:", "http:"),
                 url.replace("downloads.", "other."), url + "?x=1", url + "/../../mod.jar"]
        self.assertEqual(lib.discover("".join(f'<a href="{x}">Link</a>' for x in links)), {"2.9.1": url})
        with self.assertRaises(ValueError):
            lib.discover("<html>no clients here</html>")
        with self.assertRaises(ValueError):
            lib.discover(f'<a href="{url}"><a href="{url.replace("17-26", "17-27")}">')

    def test_batches_and_explicit_backfill(self):
        releases = {"2.8.4", "2.9.0", "2.9.2", "2.9.3", "2.9.6", "2.9.8", "2.10.0"}
        self.assertEqual(lib.pending(releases, {"2.9.6"}, ""), ["2.10.0", "2.9.8", "2.9.3", "2.9.2"])
        self.assertEqual(lib.pending({"2.8.4"}, set(), ""), [])
        self.assertEqual(lib.pending(releases, set(), "2.8.4"), ["2.8.4"])
        self.assertEqual(lib.pending(releases, {"2.8.4"}, "2.8.4"), [])
        for bad in ("2.8.0", "nightly", "../2.9.0", "2.9.0;cmd"):
            with self.assertRaises(ValueError):
                lib.pending(releases, set(), bad)

    def test_minimal_deterministic_archive(self):
        result = pack()
        self.assertEqual(result, pack())
        with zipfile.ZipFile(io.BytesIO(result)) as z:
            self.assertEqual(set(z.namelist()), {
                "NOTICE.txt", "config/DreamCoreMod.properties", "config/GTNewHorizons/dreamcraft.cfg",
                "config/NEI/client.cfg", "config/a.json", "config/a.toml", "config/a.ini",
                "config/a.config", "config/settings.properties",
            })
            self.assertIn(source("2.9.0"), z.read("NOTICE.txt").decode())
            self.assertIn(b"CC BY-NC-SA 4.0", z.read("NOTICE.txt"))
            self.assertEqual(z.read("config/NEI/client.cfg"), b"\xef\xbb\xbf# retain comments\r\nenabled=true")

    def test_wrong_release_or_wrong_pack(self):
        for extra in ({"eula.txt": "x"}, {"server.properties": "x"},
                      {"config/GTNewHorizons/dreamcraft.cfg": "S:ModPackVersion=2.9.1"},
                      {"config/DreamCoreMod.properties": None},
                      {"config/DreamCoreMod.properties": "displayedModpackVersion=2.9.0\ndisplayedModpackVersion=2.9.0"}):
            with self.assertRaises(ValueError):
                pack(extra=extra)
        with self.assertRaises(ValueError):
            pack(version="2.9.1")
        with self.assertRaises(ValueError):
            lib.build_pack(client(), "2.9.0", source("2.9.1"))

    def test_unsafe_names_and_links(self):
        # zipfile normalizes backslashes at write time on Windows.
        with self.assertRaises(ValueError):
            lib.safe_parts(r"config/a\b.cfg")
        for name in ("../a.cfg", "A.json", "sub/CON.cfg", "a:stream.cfg", "sub./x.cfg", "/x.cfg"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                pack(extra={"config/" + name: "test"})
        archive = client()
        with zipfile.ZipFile(archive, "a") as z:
            link = zipfile.ZipInfo("GTNH/.minecraft/config/link.cfg")
            link.external_attr = 0o120777 << 16
            z.writestr(link, "../../file.cfg")
        with self.assertRaises(ValueError):
            lib.build_pack(archive, "2.9.0", source("2.9.0"))

    def test_size_limits(self):
        for name in ("MAX_ENTRIES", "MAX_PACK", "MAX_FILE", "MAX_TOTAL"):
            with self.subTest(name=name), patch.object(lib, name, 1), self.assertRaises(ValueError):
                pack()

    def test_update_deduplicates_and_verifies_existing_files(self):
        clients = {"2.9.0": source("2.9.0")}
        with tempfile.TemporaryDirectory() as folder, patch.object(lib, "download", side_effect=download) as fetch:
            output = Path(folder)
            self.assertEqual(lib.update(output, clients), 0)
            self.assertEqual(lib.update(output, clients), 0)
            self.assertEqual(fetch.call_count, 1)
            index = json.loads((output / "index.json").read_bytes())
            self.assertEqual(index["schema"], 1)
            record, = index["versions"]
            path = output / "packs" / (record["sha256"] + ".zip")
            self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), record["sha256"])
            self.assertEqual(path.stat().st_size, record["size"])
            self.assertEqual(record["source"], source("2.9.0"))
            path.write_bytes(bytes(record["size"]))
            with self.assertRaises(ValueError):
                lib.update(output, clients)

    def test_retry_only_missing_versions(self):
        versions = {x: source(x) for x in ("2.9.0", "2.9.1")}

        def fail_once(url, stream, limit):
            if url == versions["2.9.1"]:
                raise OSError("simulated disconnect")
            return download(url, stream, limit)

        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder)
            with patch.object(lib, "download", side_effect=fail_once):
                self.assertEqual(lib.update(output, versions), 3)
            self.assertEqual(list(lib.load_index(output)), ["2.9.0"])
            with patch.object(lib, "download", side_effect=download) as fetch:
                self.assertEqual(lib.update(output, versions), 0)
                self.assertEqual(fetch.call_count, 1)
            self.assertEqual(list(lib.load_index(output)), ["2.9.1", "2.9.0"])


if __name__ == "__main__":
    unittest.main()
