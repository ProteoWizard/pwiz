#!/usr/bin/env python3
#
# Pins ProteoWizard's monthly releases and publishes the monthly release metadata.
#
# The monthly release of Core Windows x86_64 (bt83) is the successful default-branch build that
# finished last in its month. On the first of the next month this script pins that build, which
# exempts its installers from TeamCity's artifact cleanup, and tags it as a release. A release can
# also be made at any time from the newest build, with --latest (a "daily" release); it is permanent
# too, so people can depend on it, and its month still gets its regular release when it ends.
#
# A release's tag identifies its installer: the commit date and git SHA from the installer version
# (4.0.YYDOY-sha, or 3.0.YYDOY.sha for the C++ builds), so the SHA has the installer's length:
#
#   release-YYYY-MM-DD-sha         a month's release
#   release-daily-YYYY-MM-DD-sha   a release made with --latest
#
# The archive seed builds of months before 2026-10 are month releases that ran on a PR branch with a
# seed.commit parameter.
#
# Signed releases. bt83's installers are unsigned, and signing a finished installer cannot reach the
# files inside it, so the publish job (ProteoWizard_PublishMonthlyRelease) rebuilds the release's
# commit with signing on and publishes the signed installers as its own artifacts. It runs this script
# twice around that rebuild:
#
#   --plan-file FILE      chooses the build to release and writes the plan (build, tag, commit) to
#                         FILE, changing nothing in TeamCity; no plan is written when there is nothing
#                         to release
#   --release-plan FILE   after the rebuild: checks the signed installers in --signed-dir have the
#                         planned version, publishes them as this build's (--build-id) artifacts and
#                         waits until they can be downloaded, and only then pins and tags the bt83
#                         build, tags this build with the same release tag, and writes the metadata,
#                         pointing the release at this build's signed installers. Without a plan file
#                         it only writes the metadata. When the --unsigned-file exists (the planned
#                         commit predates installer signing), the bt83 build is released unsigned.
#
# A release's installers are those of the publish build with the same release tag, if there is one
# (a signed release), else those of the bt83 build (releases from before signing).
#
# Without either option the script releases the build directly, unsigned, as it did before signing.
#
# The metadata the download page reads, for the TeamCity config to upload beside releases/bt83.xml:
#
#   bt83-monthly.xml   the newest release, in the same format as bt83.xml; a signed release names
#                      the configuration holding its installers: <artifacts config="...">
#   bt83-archive.json  every release, newest first (a month's release after a daily one the same day):
#                      {"releases": [{"tag", "date", "daily", "version", "buildId", "commit", "artifacts",
#                                     "artifactsConfig", "artifactsBuildId"}]}
#                      buildId is the bt83 build released; artifactsConfig and artifactsBuildId, present
#                      for a signed release, say where its artifacts are
#
# A release is any pinned, successful bt83 build on any branch with a release tag; a build can hold
# both a daily and a month's tag. Releasing what is already released does nothing, so the script is
# safe to rerun. A build without installers is never released.
#
# Usage:
#   publish_monthly_release.py [--month YYYY-MM | --latest] [--dry-run]
#                              (--plan-file FILE [--commit-file FILE]
#                               | --release-plan FILE --signed-dir DIR --build-id ID --output-dir DIR
#                                 [--unsigned-file FILE]
#                               | --output-dir DIR [--commit-file FILE])
#                              [--teamcity-user USER --teamcity-password PASSWORD | --teamcity-token TOKEN]
#
# --month defaults to the previous month (by the TeamCity server's local time). --latest releases the
# newest successful default-branch build instead. --dry-run reports what would be released without
# changing anything in TeamCity; the metadata files are still written, and with --release-plan they
# include the planned release as the real run would. Without credentials the script reads TeamCity as
# a guest, which only allows --dry-run. --commit-file writes the commit of the build being released;
# when nothing is released the file is not written.

import argparse
import base64
import datetime
import json
import os
import re
import sys
import time
import urllib.error
import urllib.request

TEAMCITY_URL = "https://teamcity.labkey.org"
# Where TeamCity stores artifacts, as <project>/<build configuration>/<build id>/<path>; the download
# page links to release artifacts here
ARTIFACT_STORAGE_URL = "https://mc-tca-01.s3.us-west-2.amazonaws.com/ProteoWizard"
BUILD_TYPE = "bt83"
# The configuration that rebuilds a release signed and holds its signed installers
PUBLISH_BUILD_TYPE = "ProteoWizard_PublishMonthlyRelease"
RELEASE_TAG = re.compile(r"^release-(daily-)?(\d{4}-\d{2}-\d{2})-([0-9a-f]{7,40})$")
# 4.0.YYDOY-sha (.NET build) or 3.0.YYDOY.sha (C++ build)
INSTALLER_VERSION = re.compile(r"^\d+\.\d+\.(\d{2})(\d{3})[-.]([0-9a-f]{7,40})$")
# The files a release publishes, as releases/bt83.xml lists them (system.artifact.paths in bt83):
# the installers and the version file, from the .NET build (2026-10 onward) or the C++ build
INSTALLER = re.compile(r"^(ProteoWizard-[\w\-.]+\.exe|pwiz-setup-[\w\-.]+\.msi)$")
RELEASE_ARTIFACT = re.compile(r"^(ProteoWizard-[\w\-.]+\.exe|installer-version\.txt|pwiz-setup-[\w\-.]+\.msi|VERSION)$")
VERSION_FILES = ["installer-version.txt", "VERSION"]
# How many recent default-branch builds to search for the last one of a month (~50 per month)
RECENT_BUILD_COUNT = 300


def main():
    parser = argparse.ArgumentParser(description="Pin bt83's monthly releases and write the monthly release metadata")
    parser.add_argument("--output-dir")
    parser.add_argument("--teamcity-user")
    parser.add_argument("--teamcity-password")
    parser.add_argument("--teamcity-token", help="Bearer token, instead of --teamcity-user/--teamcity-password")
    parser.add_argument("--month", default="", help="YYYY-MM whose last build to release; defaults to the previous month")
    parser.add_argument("--latest", action="store_true", help="Release the newest successful build (a daily release)")
    parser.add_argument("--dry-run", action="store_true", help="Report what would be released without changing TeamCity")
    parser.add_argument("--commit-file", help="Write the commit of the build being released to this file")
    parser.add_argument("--plan-file", help="Choose the build to release and write the plan here, changing nothing")
    parser.add_argument("--release-plan", help="Release the plan in this file from the signed installers")
    parser.add_argument("--signed-dir", help="With --release-plan: the directory holding the signed installers")
    parser.add_argument("--build-id", help="With --release-plan: the id of this build, whose artifacts are the signed installers")
    parser.add_argument("--unsigned-file", help="With --release-plan: if this file exists, the planned commit cannot be "
                                                "signed, and its build is released with its own unsigned installers")
    args = parser.parse_args()

    if args.teamcity_token:
        teamcity = TeamCity("/app/rest", "Bearer %s" % args.teamcity_token)
    elif args.teamcity_user and args.teamcity_password:
        credentials = base64.b64encode(("%s:%s" % (args.teamcity_user, args.teamcity_password)).encode("utf-8")).decode("ascii")
        teamcity = TeamCity("/httpAuth/app/rest", "Basic %s" % credentials)
    elif args.dry_run or args.plan_file:
        teamcity = TeamCity("/guestAuth/app/rest", None)
    else:
        parser.error("credentials are required unless --dry-run or --plan-file is given")
    if args.latest and args.month:
        parser.error("--month and --latest cannot be combined")
    if args.plan_file and args.release_plan:
        parser.error("--plan-file and --release-plan cannot be combined")
    if args.release_plan and not (args.signed_dir and args.build_id):
        parser.error("--release-plan needs --signed-dir and --build-id")
    if not args.plan_file and not args.output_dir:
        parser.error("--output-dir is required unless --plan-file is given")

    releases = find_releases(teamcity)
    if args.release_plan:
        release_from_plan(teamcity, releases, args)
        return

    for stale in (args.plan_file, args.commit_file):
        # A persistent agent keeps the last run's files, which must not be released again
        if stale and os.path.exists(stale):
            os.remove(stale)

    build, daily, description = choose_build(teamcity, releases, args, parser)
    if build is not None:
        plan = check_releasable(teamcity, releases, build, daily, description)
        if plan is not None:
            if args.commit_file:
                with open(args.commit_file, "w", newline="\n") as f:
                    f.write(plan["commit"])
                print("Commit of build %s: %s" % (build["id"], plan["commit"]))
            if args.plan_file:
                with open(args.plan_file, "w", newline="\n") as f:
                    json.dump(plan, f, indent=1)
                print("Planned: build %s (%s, finished %s), %s, as %s" % (build["id"], build.get("number"),
                      build.get("finishDate"), description, plan["tag"]))
                return
            print("%s and tag build %s (%s, finished %s), %s, as %s" % ("Dry run: would pin" if args.dry_run else "Pinning",
                  build["id"], build.get("number"), build.get("finishDate"), description, plan["tag"]))
            if not args.dry_run:
                teamcity.pin_and_tag(build["id"], plan["tag"], "Monthly release channel: %s" % description)
                releases = find_releases(teamcity)
    if not args.plan_file:
        write_metadata(args.output_dir, releases, teamcity)


def choose_build(teamcity, releases, args, parser):
    """Returns the build to release, whether it is a daily release, and its description; the build is
    None when its release already exists."""
    if args.latest:
        build = newest_successful_build(teamcity)
        held = [r for r in releases if build and r["buildId"] == build["id"]]
        if held:
            print("Build %s, the latest successful build, is already released as %s" % (build["id"], held[0]["tag"]))
            build = None
        return build, True, "the latest successful build"
    month = args.month or previous_month(teamcity.server_time())
    if not re.match(r"^\d{4}-\d{2}$", month):
        parser.error("--month must be YYYY-MM, not '%s'" % month)
    released = [r for r in releases if not r["daily"] and r["date"].startswith(month)]
    if released:
        print("%s is already released as %s" % (month, released[0]["tag"]))
        return None, False, None
    build = last_successful_build_of_month(teamcity, month)
    if build is None:
        build_problem("No successful %s build finished in %s" % (BUILD_TYPE, month))
    return build, False, "the last successful build of %s" % month


def check_releasable(teamcity, releases, build, daily, description):
    """Returns the plan for releasing build, or None if its release already exists."""
    artifacts = teamcity.artifact_names(build["id"])
    # A build whose installers were never built, or already cleaned up, would publish an empty release
    if not any(INSTALLER.match(name) for name in artifacts):
        build_problem("Build %s, %s, has no installers to release" % (build["id"], description))
    version = read_version(teamcity, build["id"], artifacts)
    tag = release_tag(version, daily)
    if tag is None:
        build_problem("Build %s, %s, has an unrecognized installer version: %s" % (build["id"], description, version))
    holder = next((r for r in releases if r["tag"] == tag), None)
    if holder:
        # The same commit, built again and released the same way
        print("##teamcity[message text='Not releasing build %s, %s: build %s is already %s' status='WARNING']"
              % (build["id"], description, holder["buildId"], tag))
        return None
    revisions = (build.get("revisions") or {}).get("revision", [])
    if not revisions:
        build_problem("Build %s, %s, has no commit" % (build["id"], description))
    return {"buildId": build["id"], "number": build.get("number"), "finishDate": build.get("finishDate", ""),
            "tag": tag, "daily": daily, "description": description, "version": version,
            "commit": revisions[0]["version"],
            "installers": sorted(name for name in artifacts if INSTALLER.match(name))}


def release_from_plan(teamcity, releases, args):
    """Releases the planned build with the signed installers this build made, then writes the metadata."""
    plan = None
    if os.path.exists(args.release_plan):
        with open(args.release_plan, encoding="utf-8") as f:
            plan = json.load(f)
    else:
        print("Nothing was planned for release")
    if plan is not None and args.unsigned_file and os.path.exists(args.unsigned_file):
        # The planned commit predates installer signing (the month the signing change merged):
        # release its own installers unsigned rather than leave the month without a release
        print("##teamcity[message text='Releasing build %s unsigned: its commit predates installer signing' status='WARNING']"
              % plan["buildId"])
        if args.dry_run:
            print("Dry run: would pin and tag build %s, %s, as %s" % (plan["buildId"], plan["description"], plan["tag"]))
        else:
            print("Pinning and tagging build %s, %s, as %s" % (plan["buildId"], plan["description"], plan["tag"]))
            teamcity.pin_and_tag(plan["buildId"], plan["tag"], "Monthly release channel: %s" % plan["description"])
            releases = find_releases(teamcity)
        plan = None
    if plan is not None:
        signed = signed_artifacts(args.signed_dir)
        signed_version = read_text(os.path.join(args.signed_dir, "installer-version.txt"))
        signed_installers = sorted(name for name in signed if INSTALLER.match(name))
        # The rebuild must reproduce the planned build's installers, or the release would publish
        # something other than what was tested
        if signed_version != plan["version"] or signed_installers != plan["installers"]:
            message = "The signed installers (%s: %s) are not the planned build's (%s: %s)" % (
                signed_version, ", ".join(signed_installers), plan["version"], ", ".join(plan["installers"]))
            if not args.dry_run:
                build_problem(message)
            # A dry run on a branch rebuilds its own commit, so its installers differ
            print("Dry run: %s" % message)
        # The metadata will send downloads to this build's artifacts, which TeamCity would otherwise
        # upload only when the build ends; and the release must not be made unless they are there
        publish_and_wait(args.signed_dir, signed, args.build_id)
        if args.dry_run:
            print("Dry run: would pin and tag build %s, %s, as %s, and tag this build %s as %s" % (
                plan["buildId"], plan["description"], plan["tag"], args.build_id, plan["tag"]))
        else:
            print("Pinning and tagging build %s, %s, as %s" % (plan["buildId"], plan["description"], plan["tag"]))
            teamcity.pin_and_tag(plan["buildId"], plan["tag"], "Monthly release channel: %s, signed installers in build %s"
                                 % (plan["description"], args.build_id))
            # This build is still running, so it tags itself rather than through the REST API
            print("##teamcity[addBuildTag '%s']" % plan["tag"])
            releases = find_releases(teamcity)
        # This build is not finished, so find_releases cannot see its installers yet
        current = next((r for r in releases if r["tag"] == plan["tag"]), None)
        if current is None:
            match = RELEASE_TAG.match(plan["tag"])
            current = {"tag": plan["tag"], "date": match.group(2), "daily": plan["daily"], "buildId": plan["buildId"],
                       "commit": plan["commit"], "_sourceArtifacts": plan["installers"] + ["installer-version.txt"],
                       "_finishDate": plan["finishDate"]}
            releases.append(current)
        current["artifactsConfig"] = PUBLISH_BUILD_TYPE
        current["artifactsBuildId"] = int(args.build_id)
        current["artifacts"] = signed
    write_metadata(args.output_dir, releases, teamcity)


def publish_and_wait(signed_dir, names, build_id, timeout_minutes=30):
    """Publishes the signed artifacts now and waits until each can be downloaded from artifact storage."""
    for name in names:
        print("##teamcity[publishArtifacts '%s']" % os.path.join(signed_dir, name).replace("\\", "/"))
    sys.stdout.flush()
    deadline = datetime.datetime.now() + datetime.timedelta(minutes=timeout_minutes)
    pending = list(names)
    while pending:
        url = "%s/%s/%s/%s" % (ARTIFACT_STORAGE_URL, PUBLISH_BUILD_TYPE, build_id, pending[0])
        try:
            with urllib.request.urlopen(urllib.request.Request(url, method="HEAD"), timeout=60):
                print("Published %s" % pending.pop(0))
                continue
        except urllib.error.HTTPError as e:
            if e.code not in (403, 404) and e.code < 500:
                raise
        except (urllib.error.URLError, TimeoutError, ConnectionError) as e:
            # A network blip while polling must not fail a release whose signatures are already spent
            print("Polling %s: %s; retrying" % (pending[0], e))
        if datetime.datetime.now() > deadline:
            build_problem("The signed installers were not in artifact storage after %d minutes: %s"
                          % (timeout_minutes, ", ".join(pending)))
        time.sleep(15)


def signed_artifacts(signed_dir):
    names = sorted(name for name in os.listdir(signed_dir) if RELEASE_ARTIFACT.match(name))
    if not any(INSTALLER.match(name) for name in names):
        build_problem("No signed installers in %s" % signed_dir)
    return names


def read_text(path):
    with open(path, encoding="utf-8-sig") as f:
        return f.read().strip()


def build_problem(description):
    escaped = description.replace("|", "||").replace("'", "|'").replace("[", "|[").replace("]", "|]")
    print("##teamcity[buildProblem description='%s']" % escaped)
    sys.exit(1)


def release_tag(version, daily):
    """Returns release-[daily-]YYYY-MM-DD-sha for an installer version, or None if it is not one."""
    match = INSTALLER_VERSION.match(version)
    if not match:
        return None
    date = datetime.date(2000 + int(match.group(1)), 1, 1) + datetime.timedelta(days=int(match.group(2)) - 1)
    return "release-%s%s-%s" % ("daily-" if daily else "", date.isoformat(), match.group(3))


class TeamCity:
    def __init__(self, rest_root, auth):
        self._rest_url = TEAMCITY_URL + rest_root
        self._auth = auth

    def request(self, method, path, payload=None):
        # JSON bodies only: the proxy in front of teamcity.labkey.org rejects XML request bodies
        data = json.dumps(payload).encode("utf-8") if payload is not None else None
        request = urllib.request.Request(self._rest_url + path, data=data, method=method)
        if self._auth:
            request.add_header("Authorization", self._auth)
        request.add_header("Accept", "application/json")
        if data is not None:
            request.add_header("Content-Type", "application/json")
        with urllib.request.urlopen(request, timeout=60) as response:
            body = response.read().decode("utf-8")
        return json.loads(body) if body else None

    def server_time(self):
        # e.g. "20261101T060000-0700"; months follow the server's local time, as the build dates do
        return self.request("GET", "/server?fields=currentTime")["currentTime"]

    def builds(self, locator, fields):
        return self.request("GET", "/builds?locator=%s&fields=build(%s)" % (locator, fields)).get("build", [])

    def artifact_names(self, build_id):
        files = self.request("GET", "/builds/id:%s?fields=artifacts(file(name))" % build_id).get("artifacts") or {}
        return [f["name"] for f in files.get("file", [])]

    def artifact_text(self, build_id, name):
        # TeamCity redirects artifact content to S3, which rejects a forwarded Authorization header,
        # so read it as a guest; the download page links to release artifacts as a guest too
        url = "%s/guestAuth/app/rest/builds/id:%s/artifacts/content/%s" % (TEAMCITY_URL, build_id, name)
        with urllib.request.urlopen(url, timeout=60) as response:
            return response.read().decode("utf-8")

    def pin_and_tag(self, build_id, tag, comment):
        self.request("PUT", "/builds/id:%s/pinInfo" % build_id, {"status": True, "comment": {"text": comment}})
        self.request("POST", "/builds/id:%s/tags" % build_id, {"tag": [{"name": tag}]})


def previous_month(teamcity_time):
    year, month = int(teamcity_time[0:4]), int(teamcity_time[4:6])
    first_of_month = datetime.date(year, month, 1)
    return (first_of_month - datetime.timedelta(days=1)).strftime("%Y-%m")


def find_releases(teamcity):
    """Returns a release for every release tag on a pinned, successful bt83 build, with its signed
    installers' location when a publish build holds them."""
    fields = "id,status,finishDate,defaultBranch,tags(tag(name)),revisions(revision(version)),properties(property(name,value)),artifacts(file(name))"
    # lookupLimit: by default TeamCity only searches the most recent builds, and bt83 also builds
    # every PR, so years-old releases would silently drop out of the archive
    locator = "buildType:%s,branch:default:any,pinned:true,status:SUCCESS,count:1000,lookupLimit:1000000" % BUILD_TYPE
    releases = []
    for build in teamcity.builds(locator, fields):
        for tag in (build.get("tags") or {}).get("tag", []):
            match = RELEASE_TAG.match(tag.get("name", ""))
            if match:
                releases.append(to_release(tag["name"], bool(match.group(1)), match.group(2), build))
    signed = signed_releases(teamcity)
    for release in releases:
        holder = signed.get(release["tag"])
        if holder:
            release["artifactsConfig"] = PUBLISH_BUILD_TYPE
            release["artifactsBuildId"] = holder["id"]
            release["artifacts"] = holder["artifacts"]
    return releases


def signed_releases(teamcity):
    """Returns the publish builds holding signed installers, by release tag."""
    # Finished, any status, cancelled included (TeamCity leaves cancelled builds out unless asked): a
    # publish build that failed or was cancelled after the release was made still holds the
    # release's signed installers
    locator = "buildType:%s,branch:default:true,state:finished,canceled:any,count:1000,lookupLimit:1000000" % PUBLISH_BUILD_TYPE
    holders = {}
    for build in teamcity.builds(locator, "id,tags(tag(name)),artifacts(file(name))"):
        artifacts = sorted(f["name"] for f in (build.get("artifacts") or {}).get("file", []) if RELEASE_ARTIFACT.match(f["name"]))
        if not any(INSTALLER.match(name) for name in artifacts):
            continue
        for tag in (build.get("tags") or {}).get("tag", []):
            if RELEASE_TAG.match(tag.get("name", "")) and tag["name"] not in holders:
                holders[tag["name"]] = {"id": build["id"], "artifacts": artifacts}
    return holders


def to_release(tag, daily, date, build):
    artifacts = [f["name"] for f in (build.get("artifacts") or {}).get("file", []) if RELEASE_ARTIFACT.match(f["name"])]
    properties = {p["name"]: p.get("value", "") for p in (build.get("properties") or {}).get("property", [])}
    revisions = (build.get("revisions") or {}).get("revision", [])
    # A seed build ran on a PR branch and checked out its seed.commit parameter in place of that
    # branch. Guests cannot see build parameters, so a guest dry run leaves a seed's commit empty
    # rather than report the PR branch's.
    if build.get("defaultBranch", False):
        commit = revisions[0]["version"] if revisions else ""
    else:
        commit = properties.get("seed.commit", "")
    return {"tag": tag, "date": date, "daily": daily, "buildId": build["id"], "commit": commit, "artifacts": artifacts,
            # Not published: the bt83 build's own artifacts, for its version; and what orders
            # releases of the same date
            "_sourceArtifacts": artifacts, "_finishDate": build.get("finishDate", "")}


def release_order(release):
    # Newest last: by commit date, then by when the build finished, then a month's release after a
    # daily release of the same build
    return (release["date"], parse_teamcity_time(release["_finishDate"]), 0 if release["daily"] else 1)


def parse_teamcity_time(text):
    return datetime.datetime.strptime(text, "%Y%m%dT%H%M%S%z")


def recent_successful_builds(teamcity):
    locator = "buildType:%s,branch:default:true,status:SUCCESS,state:finished,count:%d" % (BUILD_TYPE, RECENT_BUILD_COUNT)
    return teamcity.builds(locator, "id,number,finishDate,revisions(revision(version))")


def newest_successful_build(teamcity):
    builds = recent_successful_builds(teamcity)
    return max(builds, key=lambda b: parse_teamcity_time(b["finishDate"])) if builds else None


def last_successful_build_of_month(teamcity, month):
    """Returns the successful default-branch bt83 build that finished last in month."""
    yyyymm = month.replace("-", "")
    in_month = [b for b in recent_successful_builds(teamcity) if b.get("finishDate", "").startswith(yyyymm)]
    return max(in_month, key=lambda b: parse_teamcity_time(b["finishDate"])) if in_month else None


def read_version(teamcity, build_id, artifacts):
    # The version file is the published contract for the installer version; its name format is
    # not (see scripts/installer/build.ps1). The C++ build's VERSION separates the parts with spaces.
    for name in VERSION_FILES:
        if name in artifacts:
            return ".".join(teamcity.artifact_text(build_id, name).split()) if name == "VERSION" \
                else teamcity.artifact_text(build_id, name).strip()
    return ""


def write_metadata(output_dir, releases, teamcity):
    os.makedirs(output_dir, exist_ok=True)
    ordered = []
    for release in sorted(releases, key=release_order, reverse=True):
        published = {key: value for key, value in release.items() if not key.startswith("_")}
        # The version is the bt83 build's: a signed release's own build may still be running
        published["version"] = read_version(teamcity, release["buildId"], release["_sourceArtifacts"])
        ordered.append(published)
    with open(os.path.join(output_dir, BUILD_TYPE + "-archive.json"), "w", newline="\n") as f:
        json.dump({"releases": ordered}, f, indent=1)
    if ordered:
        latest = ordered[0]
        config = latest.get("artifactsConfig")
        build_id = latest.get("artifactsBuildId", latest["buildId"])
        with open(os.path.join(output_dir, BUILD_TYPE + "-monthly.xml"), "w", newline="\n") as f:
            f.write('<artifacts config="%s">' % config if config else "<artifacts>")
            for name in latest["artifacts"]:
                f.write("<artifact>/guestAuth/app/rest/builds/id:%s/artifacts/content/%s</artifact>" % (build_id, name))
            f.write("</artifacts>")
    print("Wrote %d releases to %s; latest: %s" % (len(ordered), output_dir, ordered[0]["tag"] if ordered else "none"))


if __name__ == "__main__":
    main()
