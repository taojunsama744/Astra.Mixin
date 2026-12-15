"""Run a trusted Windows OpenRA kit in real, visible, self-closing single-player windows."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import struct
import subprocess
import zlib

from check_pulse import require


def digest(file):
    return sha256(file.read_bytes()).hexdigest()


def map_pixels(png):
    # The pinned client writes non-interlaced, unfiltered RGBA8 PNGs. Look only at
    # the map interior so a bright sidebar over empty terrain cannot pass this check.
    require(png.startswith(b"\x89PNG\r\n\x1a\n") and png.endswith(b"IEND\xaeB\x60\x82"), "Incomplete screenshot")
    width, height = struct.unpack(">II", png[16:24])
    require(png[24:29] == bytes([8, 6, 0, 0, 0]) and 640 <= width <= 8192 and 360 <= height <= 8192,
            "Unexpected OpenRA screenshot format")
    parts, offset = [], 8
    while offset < len(png):
        length, kind = struct.unpack_from(">I4s", png, offset)
        if kind == b"IDAT":
            parts.append(png[offset + 8:offset + 8 + length])
        offset += 12 + length
    stride = 4 * width + 1
    raw = zlib.decompressobj().decompress(b"".join(parts), stride * height + 1)
    require(len(raw) == stride * height and not any(raw[::stride]), "Unexpected scanline format")
    lit = 0
    for y in range(height // 4, height * 3 // 4):
        row = y * stride + 1
        for x in range(width // 4, width * 7 // 10):
            i = row + 4 * x
            lit += max(raw[i:i + 3]) > 20
    require(lit > width * height // 100, f"Empty map view ({lit} lit pixels). Check the camera and renderer.")
    return lit


def inspect_run(log, image, price):
    lines = log.splitlines()
    renderer = next((line for line in lines if line.startswith("OpenGL renderer: ")), None)
    require(renderer and "Game started." in log and "ASTRA_CLIENT_OK" in lines and
            "ASTRA_CLIENT_FAILED" not in log, log[-1500:])
    rows = [json.loads(line.removeprefix("ASTRA_CLIENT ")) for line in lines if line.startswith("ASTRA_CLIENT ")]
    require([r["tick"] for r in rows] == [1, 65, 150, 260, 375, 400], rows)
    require(all(r["uid"] == "7e767f4aef4530b9a79842a240db60a6bd8d9e6c" and not r["ended"] and
                r["player"] == rows[0]["player"] and r["cash"] + r["spent"] == 5000 for r in rows), rows)
    require(all(a["frame"] < b["frame"] for a, b in zip(rows, rows[1:])), "Renderer did not advance")
    require(rows[0]["cash"] == 5000 and "mcv" in rows[0]["actors"] and
            "fact" in rows[1]["actors"] and rows[1]["spent"] == 0, rows)
    # Price affects build time. Observe settlement instead of assuming tick 260.
    payments = [json.loads(line.removeprefix("ASTRA_RECEIPT ")) for line in lines if line.startswith("ASTRA_RECEIPT ")]
    require(len(payments) == 1 and 65 < payments[0]["tick"] <= 375, payments)
    receipt, end = payments[0], rows[-1]
    require(receipt["spent"] == receipt["plantPaid"] == end["plantPaid"] == price and
            receipt["cash"] == 5000 - price and end["spent"] >= price, rows)
    require(all({"fact", "powr"} <= set(r["actors"]) for r in rows[-2:]), "Placement failed")
    png = image.read_bytes()
    visible = map_pixels(png)
    return dict(renderer=renderer, snapshots=rows, firstCost=price, receiptTick=receipt["tick"], afterPayment=receipt["cash"],
                laterSpending=end["spent"] - price, imageSha256=digest(image),
                resolution=struct.unpack(">II", png[16:24]), litMapPixels=visible)


def check(kit, custom_price, prices=False):
    profile = kit / "ClientSupport"
    game = kit / "Game"
    require(os.name == "nt" and (kit / "Client.cmd").is_file() and (game / "RedAlert.dll").is_file()
            and (profile / "Content/ra/v2/conquer.mix").is_file(), "Use a prepared Windows kit with Game and ClientSupport.")
    if custom_price is not None:
        require((kit / "MyPlant/Mod.csproj").is_file(), "Generate and edit MyPlant first.")
    inputs = {p: digest(p) for p in game.rglob("*") if p.is_file()}
    modes = [("original", ["--original"], 300), ("half", [], 150)]
    steps = {"original": [300, 300, 300, 300], "half": [300, 300, 150, 150],
             "fee": [300, 300, 300, 360], "stack": [300, 300, 150, 210],
             "feeFirst": [300, 360, 180, 180], "restored": [300, 300, 300, 300]}
    if prices:
        modes.extend([("fee", ["--fee"], 360), ("stack", ["--stack"], 210),
                      ("feeFirst", ["--fee-first"], 180)])
    if custom_price is not None:
        modes.append(("custom", ["--custom"], custom_price))
    modes.append(("restored", ["--original"], 300))
    cases = {}
    for case, flags, expected in modes:
        print(f"Starting {case}. Let the window finish automatically.", flush=True)
        logs = set(profile.glob("client-*.log"))
        captures = set((profile / "Screenshots").rglob("*.png"))
        result = subprocess.run([os.environ["COMSPEC"], "/d", "/c", "Client.cmd", *flags, "--no-pause"],
                                cwd=kit, env=dict(os.environ, OPENRA_DIR=str(game)), capture_output=True,
                                encoding="utf-8", errors="replace")
        require(result.returncode == 0, result.stdout[-1600:] + result.stderr[-600:])
        new_logs = set(profile.glob("client-*.log")) - logs
        images = set((profile / "Screenshots").rglob("*.png")) - captures
        require(len(new_logs) == len(images) == 1, "Expected one new game log and screenshot")
        log, image = new_logs.pop(), images.pop()
        text = log.read_text(encoding="utf-8")
        run = inspect_run(text, image, expected)
        if prices and case in steps:
            traces = [json.loads(line.removeprefix("ASTRA_PRICE ")) for line in text.splitlines()
                      if line.startswith("ASTRA_PRICE ")]
            require(traces, "Missing the production order price trace")
            fields = ["original", "afterEarly", "afterDiscount", "final"]
            require(all([trace[f] for f in fields] == steps[case] for trace in traces), traces)
            run["orderPriceTrace"] = traces[0]
            run["priceQueries"] = len(traces)
            require(run["firstCost"] == traces[0]["final"], "Order and payment disagree")
        require("127.0.0.1" in (profile / "Logs/server.log").read_text(encoding="utf-8"), "Missing loopback session")
        run.update(screenshot=image.relative_to(kit).as_posix(), log=log.relative_to(kit).as_posix(),
                   logSha256=digest(log), loopback=True, exitCode=result.returncode)
        cases[case] = run
        print(f"PASS {case} cost {expected}, balance {run['afterPayment']}, later spending {run['laterSpending']}", flush=True)
    require(all(digest(p) == h for p, h in inputs.items()), "Original game file changed")
    return dict(originalFilesChecked=len(inputs), cases=cases)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--kit", type=Path, required=True)
    parser.add_argument("--custom-price", type=int, help="also run MyPlant and expect this completed order cost")
    parser.add_argument("--prices", action="store_true", help="check surcharge, both orders, live price trace and payment")
    parser.add_argument("--report", type=Path, required=True)
    opts = parser.parse_args()
    if opts.report.exists():
        parser.error("Choose a new report path.")
    data = check(opts.kit.resolve(), opts.custom_price, opts.prices)
    with opts.report.open("x", encoding="utf-8", newline="\n") as stream:
        stream.write(json.dumps(data, ensure_ascii=False, indent=2) + "\n")
