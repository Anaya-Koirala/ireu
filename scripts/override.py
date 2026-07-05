#!/usr/bin/env python3

# python override.py <site-website> <Yes|No|Unclear>
# python override.py --bulk
import argparse
import csv
import os
import re
import sys
from datetime import datetime

DIR = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(DIR)
CSV_PATH = os.path.join(ROOT, "data", "nsf_results.csv")
HTML_PATH = os.path.join(ROOT, "web", "nsf_results.html")
LOG_PATH = os.path.join(ROOT, "data", "manual_changelog.csv")

VALID = {"Yes", "No", "Unclear"}


def load_bulk_overrides():
    """Read manual_changelog.csv and return {site: new_status} dict."""
    if not os.path.exists(LOG_PATH):
        sys.exit(f"Changelog not found: {LOG_PATH}")

    overrides = {}
    with open(LOG_PATH, newline="", encoding="utf-8") as f:
        reader = csv.DictReader(f)
        if reader.fieldnames is None or "Site Website" not in reader.fieldnames or "New Status" not in reader.fieldnames:
            sys.exit("Changelog must have columns: Timestamp, Site Website, Old Status, New Status")
        
        for row in reader:
            site = (row.get("Site Website") or "").strip()
            status = (row.get("New Status") or "").strip()
            if not site:
                continue
            if status not in VALID:
                sys.exit(f"Invalid status '{status}' for {site} in changelog (use Yes, No, Unclear)")
            overrides[site] = status
    
    if not overrides:
        sys.exit(f"No usable rows in {LOG_PATH}")
    
    return overrides


def load_changelog():
    """Load existing changelog into dict keyed by Site Website."""
    if not os.path.exists(LOG_PATH):
        return {}
    
    changelog = {}
    with open(LOG_PATH, newline="", encoding="utf-8") as f:
        reader = csv.DictReader(f)
        if reader.fieldnames is None:
            return {}
        
        for row in reader:
            site = (row.get("Site Website") or "").strip()
            if site:
                changelog[site] = row
    
    return changelog


def apply_csv_override(overrides):
    """
    Apply overrides to CSV.
    Returns {site: old_status} dict for logging.
    """
    with open(CSV_PATH, newline="", encoding="utf-8") as f:
        rows = list(csv.reader(f))

    if not rows:
        sys.exit(f"{CSV_PATH} is empty")

    applied = {}
    for row in rows[1:]:
        if len(row) >= 5:
            site = row[1].strip()
            if site in overrides:
                applied[site] = row[2]  # old status
                row[2] = overrides[site]  # new status
                row[4] = "manual"  # source

    missing = set(overrides) - set(applied)
    for site in missing:
        print(f"  warning: no CSV row for {site}")

    with open(CSV_PATH, "w", newline="", encoding="utf-8") as f:
        csv.writer(f).writerows(rows)

    print(f"CSV updated: {len(applied)} row(s)")
    return applied


def apply_html(overrides):
    """Update HTML with new eligibility statuses."""
    if not os.path.exists(HTML_PATH):
        print(f"HTML not found (skipped): {HTML_PATH}")
        return

    with open(HTML_PATH, encoding="utf-8") as f:
        html = f.read()

    chunks = html.split("<tr ")
    for i in range(1, len(chunks)):
        for site, status in overrides.items():
            if re.search(r'href="' + re.escape(site) + r'"', chunks[i]):
                chunks[i] = re.sub(
                    r'data-elig="[^"]*"', f'data-elig="{status}"', chunks[i]
                )
                chunks[i] = re.sub(
                    r'<span class="elig [^"]*">[^<]*</span>',
                    f'<span class="elig {status}">{status}</span>',
                    chunks[i],
                )
                break

    with open(HTML_PATH, "w", encoding="utf-8") as f:
        f.write("<tr ".join(chunks))

    print(f"HTML updated: {HTML_PATH}")


def update_changelog(overrides, applied):
    """
    Update changelog to store at most one row per Site Website.
    If website exists, update the row; otherwise insert new.
    """
    changelog = load_changelog()
    stamp = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    
    for site, new_status in overrides.items():
        old_status = applied.get(site, "")
        changelog[site] = {
            "Timestamp": stamp,
            "Site Website": site,
            "Old Status": old_status,
            "New Status": new_status,
        }
    
    # Write changelog with one row per website
    with open(LOG_PATH, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["Timestamp", "Site Website", "Old Status", "New Status"])
        w.writeheader()
        for site in sorted(changelog.keys()):
            w.writerow(changelog[site])
    
    print(f"Change(s) logged: {LOG_PATH}")


def main():
    p = argparse.ArgumentParser(description="Manually override REU eligibility.")
    p.add_argument("website", nargs="?", help="Site Website to override")
    p.add_argument("status", nargs="?", help="Yes | No | Unclear")
    p.add_argument("--bulk", action="store_true", help="Apply all overrides from manual_changelog.csv")
    args = p.parse_args()

    if args.bulk:
        if args.website or args.status:
            p.error("--bulk takes no additional arguments")
        overrides = load_bulk_overrides()
    elif args.website and args.status:
        status = args.status.strip()
        if status not in VALID:
            sys.exit("Status must be one of: Yes, No, Unclear")
        overrides = {args.website.strip(): status}
    else:
        p.error("provide <website> <status>, or --bulk")

    applied = apply_csv_override(overrides)
    apply_html(overrides)
    update_changelog(overrides, applied)


if __name__ == "__main__":
    main()
