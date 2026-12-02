#!/usr/bin/env python3
"""View the foreground-activity record kept by Timetable Alert, over its REST API.

The app records the foreground window's title every 2 minutes, 08:30-16:00 on days
with lessons, and serves the record on port 7123. Lines taken while a lesson was
running start with IN-LESSON:.

    ./scripts/activity.py --host kids-pc                 # today
    ./scripts/activity.py --host kids-pc today --in-lesson
    ./scripts/activity.py --host kids-pc day yesterday
    ./scripts/activity.py --host kids-pc day 2026-12-01
    ./scripts/activity.py --host kids-pc search youtube --since 2026-11-01
    ./scripts/activity.py --host kids-pc days
    ./scripts/activity.py --host kids-pc status

The host can also come from TIMETABLEALERT_HOST, the port from TIMETABLEALERT_PORT.
"""

import argparse
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request

DEFAULT_PORT = 7123
RED = "\033[31m"
DIM = "\033[2m"
BOLD = "\033[1m"
RESET = "\033[0m"


def fetch(args, path, params=None):
    query = urllib.parse.urlencode({k: v for k, v in (params or {}).items() if v not in (None, False, "")})
    host = f"[{args.host}]" if ":" in args.host else args.host
    url = f"http://{host}:{args.port}{path}" + (f"?{query}" if query else "")
    try:
        with urllib.request.urlopen(url, timeout=args.timeout) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        try:
            message = json.load(error).get("error", error.reason)
        except ValueError:
            message = error.reason
        sys.exit(f"{url}: {error.code} {message}")
    except (urllib.error.URLError, OSError) as error:
        reason = getattr(error, "reason", error)
        sys.exit(
            f"Could not reach Timetable Alert at {args.host}:{args.port} ({reason}).\n"
            f"Is the app running, and does the Windows firewall allow TCP {args.port}? See README: 'Activity monitoring'."
        )


def colour_enabled(args):
    return not args.no_colour and sys.stdout.isatty() and os.environ.get("NO_COLOR") is None


def print_days(args, result):
    if args.json:
        print(json.dumps(result, indent=2))
        return

    days = result.get("days", [])
    if not days:
        print("No matching activity.")
        return

    colour = colour_enabled(args)
    total = lessons = 0
    for index, day in enumerate(days):
        if len(days) > 1:
            if index:
                print()
            print(f"{BOLD}{day['date']}{RESET}" if colour else f"== {day['date']} ==")
        for line in day["lines"]:
            total += 1
            in_lesson = line.startswith("IN-LESSON:")
            lessons += in_lesson
            print(f"{RED}{line}{RESET}" if colour and in_lesson else line)

    summary = f"{total} line{'s' if total != 1 else ''}, {lessons} during lessons"
    print(f"{DIM}{summary}{RESET}" if colour else summary, file=sys.stderr)


def activity(args, **params):
    params["q"] = getattr(args, "text", None)
    params["inLesson"] = "true" if args.in_lesson else None
    print_days(args, fetch(args, "/api/activity", params))


def cmd_today(args):
    activity(args, date="today")


def cmd_day(args):
    activity(args, date=args.date)


def cmd_search(args):
    activity(args, since=args.since, until=args.until)


def cmd_days(args):
    result = fetch(args, "/api/days")
    if args.json:
        print(json.dumps(result, indent=2))
    else:
        print("\n".join(result.get("days", [])) or "No activity recorded yet.")


def cmd_status(args):
    status = fetch(args, "/api/status")
    if args.json:
        print(json.dumps(status, indent=2))
        return

    state = "recording" if status["recording"] else "not recording right now"
    if not status["enabled"]:
        state = "switched off in the settings"
    print(f"{status['machine']} (Timetable Alert {status['version']}), local time {status['now']}")
    print(f"Monitoring: {state}; {status['from']}-{status['until']} on lesson days, every {status['intervalSeconds'] // 60} min")
    print(f"Lesson now: {status.get('lesson') or 'none'}")


def main():
    # Accepted before or after the command. SUPPRESS stops a subcommand's defaults from
    # overwriting a flag given before it, which is argparse's behaviour otherwise.
    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--in-lesson", action="store_true", default=argparse.SUPPRESS, help="only lines recorded during a lesson")
    common.add_argument("--json", action="store_true", default=argparse.SUPPRESS, help="print the raw JSON")
    common.add_argument("--no-colour", "--no-color", action="store_true", default=argparse.SUPPRESS, help="never colour IN-LESSON lines")

    parser = argparse.ArgumentParser(
        description="View the activity record kept by Timetable Alert.",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=(__doc__ or "\n\n").split("\n\n", 1)[1],
        parents=[common],
    )
    parser.add_argument("--host", default=os.environ.get("TIMETABLEALERT_HOST", "localhost"), help="computer running the app (default: localhost)")
    parser.add_argument("--port", type=int, default=int(os.environ.get("TIMETABLEALERT_PORT", DEFAULT_PORT)), help=f"API port (default: {DEFAULT_PORT})")
    parser.add_argument("--timeout", type=float, default=10, help="seconds to wait for the app (default: 10)")

    commands = parser.add_subparsers(dest="command")
    commands.add_parser("today", parents=[common], help="today's activity (the default)").set_defaults(func=cmd_today)

    day = commands.add_parser("day", parents=[common], help="one day's activity")
    day.add_argument("date", help="yyyy-mm-dd, today or yesterday")
    day.set_defaults(func=cmd_day)

    search = commands.add_parser("search", parents=[common], help="case-insensitive search, across every day unless limited")
    search.add_argument("text", help="text to look for, e.g. youtube")
    search.add_argument("--since", help="first day, yyyy-mm-dd / today / yesterday")
    search.add_argument("--until", help="last day, yyyy-mm-dd / today / yesterday")
    search.set_defaults(func=cmd_search)

    commands.add_parser("days", parents=[common], help="list the days that have a record").set_defaults(func=cmd_days)
    commands.add_parser("status", parents=[common], help="is it recording, and is a lesson on").set_defaults(func=cmd_status)

    args = parser.parse_args()
    for flag in ("in_lesson", "json", "no_colour"):
        setattr(args, flag, getattr(args, flag, False))
    (getattr(args, "func", None) or cmd_today)(args)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        sys.exit(130)
