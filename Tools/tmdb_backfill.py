#!/usr/bin/env python3
"""Ergänzt bereits vorhandene Episoden-NFOs aus TMDB - zugeordnet über das Sendedatum.

Gedacht für Serien wie "Bares für Rares", deren Bibliothek Staffeln nach Kalenderjahr zählt
(Staffel 2025, S2025E088), während TMDB fortlaufend zählt (Season 16) und die Staffelgrenzen
nicht auf den 1. Januar legt. Das Skript fasst <season>/<episode> nie an. Es

  * trägt <aired> (Sendedatum) ein, falls es fehlt,
  * füllt <plot> nur, wenn es leer ist (die ZDF-Beschreibung hat Vorrang; mit --overwrite-plot
    wird sie ersetzt),
  * legt das TMDB-Episodenbild als "<Videoname>-thumb.jpg" neben das Video, falls noch keins da ist.

Das Sendedatum kommt aus <aired>, sonst aus <dateadded> (so schreibt es das Plugin, in UTC),
sonst aus dem Titel ("vom 13. Januar 2025") oder dem Dateinamen ("2025-01-13").

Nur Python 3.9+ Standardbibliothek. Beispiel:

    TMDB_API_KEY=... python3 tmdb_backfill.py "/media/Serien/Bares für Rares" \
        --series https://www.themoviedb.org/tv/12345-bares-fur-rares --dry-run
"""

from __future__ import annotations

import argparse
import difflib
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from datetime import date, datetime, timezone
from pathlib import Path
from zoneinfo import ZoneInfo

API = "https://api.themoviedb.org/3"
IMAGES = "https://image.tmdb.org/t/p/original"
BERLIN = ZoneInfo("Europe/Berlin")
MIN_TITLE_SCORE = 60
MIN_TITLE_LEAD = 10
MONTHS = {
    "januar": 1, "jänner": 1, "februar": 2, "märz": 3, "maerz": 3, "april": 4, "mai": 5,
    "juni": 6, "juli": 7, "august": 8, "september": 9, "oktober": 10, "november": 11,
    "dezember": 12,
}


def parse_series_id(value: str) -> int:
    text = value.strip()
    if "/tv/" in text:
        text = text.split("/tv/", 1)[1]
    match = re.match(r"\d+", text)
    if not match:
        raise SystemExit(f"Keine TMDB-Serien-ID erkennbar in: {value!r}")
    return int(match.group(0))


class Tmdb:
    def __init__(self, api_key: str, series_id: int, language: str):
        self.api_key = api_key
        self.series_id = series_id
        self.language = language
        self._seasons: list[tuple[int, date | None]] | None = None
        self._episodes: dict[int, list[dict]] = {}

    def _get(self, path: str) -> dict | None:
        token = self.api_key.startswith("eyJ") and "." in self.api_key
        params = {"language": self.language}
        if not token:
            params["api_key"] = self.api_key
        request = urllib.request.Request(f"{API}{path}?{urllib.parse.urlencode(params)}")
        request.add_header("Accept", "application/json")
        if token:
            request.add_header("Authorization", f"Bearer {self.api_key}")
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                return json.load(response)
        except urllib.error.HTTPError as error:
            if error.code == 401:
                raise SystemExit("TMDB lehnt den API-Schlüssel ab (401).") from error
            print(f"  ! TMDB {path}: HTTP {error.code}", file=sys.stderr)
            return None

    def seasons(self) -> list[tuple[int, date | None]]:
        if self._seasons is None:
            data = self._get(f"/tv/{self.series_id}") or {}
            self._seasons = [(s["season_number"], to_date(s.get("air_date"))) for s in data.get("seasons", [])]
        return self._seasons

    def episodes(self, season: int) -> list[dict]:
        if season not in self._episodes:
            data = self._get(f"/tv/{self.series_id}/season/{season}") or {}
            self._episodes[season] = data.get("episodes", [])
        return self._episodes[season]

    def find(self, aired: date, title: str) -> dict | None:
        regular = sorted(
            ((n, d) for n, d in self.seasons() if n > 0 and d and d <= aired),
            key=lambda s: s[1],
            reverse=True,
        )
        candidates = [n for n, _ in regular[:2]]
        if any(n == 0 for n, _ in self.seasons()):
            candidates.append(0)
        for season in candidates:
            same_day = [e for e in self.episodes(season) if to_date(e.get("air_date")) == aired]
            if same_day:
                return choose(same_day, title)
        return None


def token_sort_ratio(a: str, b: str) -> int:
    norm = lambda s: " ".join(sorted(re.findall(r"\w+", s.lower())))
    return round(difflib.SequenceMatcher(None, norm(a), norm(b)).ratio() * 100)


def choose(same_day: list[dict], title: str) -> dict | None:
    if len(same_day) == 1:
        return same_day[0]
    scored = sorted(((token_sort_ratio(title, e.get("name") or ""), e) for e in same_day), key=lambda s: s[0], reverse=True)
    (best, episode), (second, _) = scored[0], scored[1]
    return episode if best >= MIN_TITLE_SCORE and best - second >= MIN_TITLE_LEAD else None


def to_date(value: str | None) -> date | None:
    try:
        return date.fromisoformat(value) if value else None
    except ValueError:
        return None


def air_date(root: ET.Element, nfo: Path) -> date | None:
    aired = to_date((root.findtext("aired") or "").strip()[:10])
    if aired:
        return aired
    added = (root.findtext("dateadded") or "").strip()
    if added:
        try:
            utc = datetime.strptime(added, "%Y-%m-%d %H:%M:%S").replace(tzinfo=timezone.utc)
            return utc.astimezone(BERLIN).date()
        except ValueError:
            pass
    title = root.findtext("title") or ""
    match = re.search(r"(\d{1,2})\.\s*([A-Za-zÄÖÜäöü]+)\s+(\d{4})", title)
    if match and match.group(2).lower() in MONTHS:
        return date(int(match.group(3)), MONTHS[match.group(2).lower()], int(match.group(1)))
    match = re.search(r"(\d{4})-(\d{2})-(\d{2})", nfo.stem)
    if match:
        return date(int(match.group(1)), int(match.group(2)), int(match.group(3)))
    return None


def download(url: str, target: Path) -> None:
    part = target.with_name(target.name + ".part")
    with urllib.request.urlopen(url, timeout=60) as response, open(part, "wb") as out:
        out.write(response.read())
    part.replace(target)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folder", type=Path, help="Serienordner (wird rekursiv durchsucht)")
    parser.add_argument("--series", required=True, help="TMDB-Serien-ID oder TMDB-Link")
    parser.add_argument("--api-key", default=os.environ.get("TMDB_API_KEY"), help="TMDB-API-Schlüssel (sonst Umgebungsvariable TMDB_API_KEY)")
    parser.add_argument("--language", default="de-DE")
    parser.add_argument("--overwrite-plot", action="store_true", help="vorhandene Beschreibung durch TMDB ersetzen")
    parser.add_argument("--no-images", action="store_true", help="keine Episodenbilder laden")
    parser.add_argument("--dry-run", action="store_true", help="nur anzeigen, nichts schreiben")
    args = parser.parse_args()

    if not args.api_key:
        parser.error("Kein API-Schlüssel: --api-key angeben oder TMDB_API_KEY setzen.")
    if not args.folder.is_dir():
        parser.error(f"Ordner nicht gefunden: {args.folder}")

    tmdb = Tmdb(args.api_key.strip(), parse_series_id(args.series), args.language)
    stats = {"nfo": 0, "matched": 0, "plot": 0, "image": 0, "aired": 0, "nodate": 0, "nomatch": 0}

    for nfo in sorted(args.folder.rglob("*.nfo")):
        try:
            tree = ET.parse(nfo)
        except ET.ParseError as error:
            print(f"  ! {nfo.name}: kein gültiges XML ({error})", file=sys.stderr)
            continue
        root = tree.getroot()
        if root.tag != "episodedetails":
            continue
        stats["nfo"] += 1

        aired = air_date(root, nfo)
        if aired is None:
            stats["nodate"] += 1
            print(f"  ? {nfo.name}: kein Sendedatum gefunden")
            continue

        changed = []
        if root.find("aired") is None:
            ET.SubElement(root, "aired").text = aired.isoformat()
            changed.append("aired")
            stats["aired"] += 1

        episode = tmdb.find(aired, root.findtext("title") or "")
        if episode is None:
            stats["nomatch"] += 1
            print(f"  - {nfo.name} ({aired:%d.%m.%Y}): kein eindeutiger TMDB-Treffer")
        else:
            stats["matched"] += 1
            overview = (episode.get("overview") or "").strip()
            plot = root.find("plot")
            if overview and (plot is None or not (plot.text or "").strip() or args.overwrite_plot):
                if plot is None:
                    plot = ET.SubElement(root, "plot")
                plot.text = overview
                changed.append("plot")
                stats["plot"] += 1

            thumb = nfo.with_name(nfo.stem + "-thumb.jpg")
            still = episode.get("still_path")
            if still and not args.no_images and not thumb.exists():
                if not args.dry_run:
                    try:
                        download(IMAGES + still, thumb)
                    except (urllib.error.URLError, OSError) as error:
                        print(f"  ! {thumb.name}: {error}", file=sys.stderr)
                        still = None
                if still:
                    changed.append("bild")
                    stats["image"] += 1

            print(f"  + {nfo.name} ({aired:%d.%m.%Y}) -> TMDB S{episode.get('season_number')}E{episode.get('episode_number')} {episode.get('name')!r}: {', '.join(changed) or 'nichts zu tun'}")

        if changed and not args.dry_run and set(changed) - {"bild"}:
            tree.write(nfo, encoding="UTF-8", xml_declaration=True)

    print()
    print(f"{stats['nfo']} Episoden-NFOs, {stats['matched']} TMDB-Treffer, {stats['nomatch']} ohne Treffer, {stats['nodate']} ohne Datum.")
    print(f"Ergänzt: {stats['plot']} Beschreibungen, {stats['image']} Bilder, {stats['aired']} Sendedaten." + (" (Probelauf - nichts geschrieben)" if args.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
