"""Opens a GitHub issue when No Man's Sky gets a new Steam build, so a game update is noticed without checking Steam.

Run daily by .github/workflows/nms-update-watch.yml. Stateless: the issue title carries the Steam build id, so a build
that already has an issue (open or closed) is skipped. A build older than MAX_AGE_DAYS is never reported, which keeps
the first run (and runs after a long outage) from opening an issue for a build ArtifactX already supports.

The Steam build id (depot build, e.g. 27085133) is not NMS.exe's FileVersion (e.g. 187408) that
src/ArtifactX.GameData/TestedGameRelease.cs uses; the game's own build number is read from NMS.exe after updating.

Set DRY_RUN=1 to print what would be filed without touching GitHub.
"""

import json
import os
import subprocess
import sys
import time
import urllib.request

APP_ID = "275850"
MAX_AGE_DAYS = 7
LABEL = "game-update"


def get_json(url: str) -> dict:
    req = urllib.request.Request(url, headers={"User-Agent": "nms-update-watch"})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.load(resp)


def gh(*args: str) -> str:
    return subprocess.run(["gh", *args], check=True, capture_output=True, text=True).stdout


def main() -> int:
    public = get_json(f"https://api.steamcmd.net/v1/info/{APP_ID}")["data"][APP_ID]["depots"]["branches"]["public"]
    build = public["buildid"]
    updated = int(public["timeupdated"])
    updated_text = time.strftime("%Y-%m-%d %H:%M UTC", time.gmtime(updated))
    print(f"Steam public build {build}, updated {updated_text}")

    age_days = (time.time() - updated) / 86400
    if age_days > MAX_AGE_DAYS:
        print(f"Build is {age_days:.0f} days old; not reporting.")
        return 0

    title = f"NMS update: Steam build {build}"
    dry_run = os.environ.get("DRY_RUN") == "1"
    if not dry_run:
        found = json.loads(gh("issue", "list", "--state", "all", "--search", f'"{title}" in:title',
                              "--json", "title", "--limit", "20"))
        if any(i["title"] == title for i in found):
            print("Already reported.")
            return 0

    news = get_json("https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/"
                    f"?appid={APP_ID}&count=10&feeds=steam_community_announcements")["appnews"]["newsitems"]
    recent = [n for n in news if n["date"] >= updated - 3 * 86400]
    notes = "\n".join(f"- [{n['title']}]({n['url']})" for n in recent) or "- None posted on Steam yet."

    body = f"""No Man's Sky has a new Steam build: **{build}**, updated {updated_text}.

Recent Steam announcements (patch notes):
{notes}

Checklist:
- [ ] Update the game, then note NMS.exe's FileVersion (the game's build number)
- [ ] `python scripts/libmbin/gen.py diff` (the usual two false NEW: GcMultiColouriseComponentData, GcScanEffectComponentData)
- [ ] If structures changed: check upstream MBINCompiler releases, `gen.py write`, build libMBIN and the app
- [ ] Full `DataCataloger build-all` into a scratch file: no "failed to decode"; compare tables with the old catalog
- [ ] Update `TestedGameRelease.cs`, `THIRD-PARTY-NOTICES.md` and `CHANGELOG.md`

Opened automatically by the NMS update watch workflow."""

    if dry_run:
        print(f"Would open: {title}\n\n{body}")
        return 0

    subprocess.run(["gh", "label", "create", LABEL, "--color", "d93f0b",
                    "--description", "A No Man's Sky game update to check"], capture_output=True)
    print(gh("issue", "create", "--title", title, "--body", body, "--label", LABEL))
    return 0


if __name__ == "__main__":
    sys.exit(main())
