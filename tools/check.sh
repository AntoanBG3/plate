#!/bin/bash
# The same checks run in CI and before any production deployment.
set -euo pipefail
cd "$(dirname "$0")/.."

# CI spreads the tests over five runners: the Web tests and the browser tests in Chromium in two parts each, and those in
# WebKit. Without arguments, run the entire deployment gate: every test project, one after another. Through the solution,
# the Web and browser suites ran at once, and their per-class databases together filled Docker Desktop's disk ("No space
# left on device", 2026-11-14 and 2026-11-15).
ci=true
browser_deps=false
part=""
engine=""
case "${1:-}" in
    "") ci=false; projects=(Core Web E2E) ;;
    --browser-deps) ci=false; projects=(Core Web E2E); browser_deps=true ;;
    --ci-core-web) projects=(Core Web); part=first ;;
    --ci-web-rest) projects=(Web); part=rest ;;
    --ci-chromium-first) projects=(E2E); engine=chromium; part=first ;;
    --ci-chromium-rest) projects=(E2E); engine=chromium; part=rest ;;
    --ci-webkit) projects=(E2E); engine=webkit ;;
    *) echo "Usage: $0 [--browser-deps | --ci-core-web | --ci-web-rest | --ci-chromium-first | --ci-chromium-rest | --ci-webkit]" >&2; exit 2 ;;
esac

# On a shared machine, wait for any other build or test run first. CI's runners have nothing else to do.
if [ "$ci" = false ] && [ -z "${HEAVY_WORK_LOCKED:-}" ] && command -v flock > /dev/null; then
    exec bash tools/one-at-a-time.sh bash tools/check.sh "$@"
fi

work=$(mktemp -d)
trap 'kill $(jobs -p) 2> /dev/null || true; rm -rf "$work"' EXIT

# CHECK_RESULTS_DIR, when set (CI sets it), receives a .trx result file per test run, and on the browser jobs the
# Playwright traces of retried tests; CI uploads it when a job fails.
results=${CHECK_RESULTS_DIR:-$work/results}

project() { echo "tests/Plate.$1.Tests"; }
dll() { echo "tests/Plate.$1.Tests/bin/Release/net10.0/Plate.$1.Tests.dll"; }

# Prints the filter for one part of a project's tests: every other test class by name ("first"), or all the rest. The rest
# is "not in the first" rather than a list of its own, so no test can fall between the two. Taking every other class splits
# the time well enough (on 2026-12-24 Chromium's 139 s and 150 s of test time, and Web's 163 s and 225 s, where the first
# part's runner also has the JavaScript and Core tests). Arguments after the project limit the classes that are counted.
part_filter() {
    local project=$1 listed classes op='~' join='|'
    shift
    [ "$part" = first ] || { op='!~'; join='&'; }
    listed=$(dotnet test "$(dll "$project")" --list-tests "$@") || return 1
    classes=$(sed -nE "s/^ +(Plate\.$project\.Tests\.[A-Za-z0-9_]+)\..*/\1/p" <<< "$listed" | LC_ALL=C sort -u | awk 'NR % 2 == 1')
    [ -n "$classes" ] || { echo "Couldn't list the $project test classes to split them." >&2; return 1; }
    awk -v op="$op" -v join="$join" '{ printf "%sFullyQualifiedName%s%s.", (NR > 1 ? join : ""), op, $0 }' <<< "$classes"
}

# Downloads what the tests need on CI's empty runners: Postgres, and a browser job's browser. Runs while the compiler works.
prepare() {
    docker pull --quiet postgres:18 &
    if [ -n "$engine" ]; then
        install_browser
    fi
    wait $!
}

# Installs the browser of one of CI's browser jobs (unless the cache had it) and the Ubuntu packages it needs.
install_browser() {
    local package version apt_config mirrors=/etc/apt/apt-mirrors.txt try
    local -a playwright
    # Playwright runs from its NuGet package. Restore writes the .metadata file last, once the rest is unpacked.
    version=$(sed -nE 's/.*"Microsoft\.Playwright" Version="([^"]+)".*/\1/p' "$(project E2E)/Plate.E2E.Tests.csproj")
    package=${NUGET_PACKAGES:-$HOME/.nuget/packages}/microsoft.playwright/$version
    for _ in {1..480}; do
        [ ! -f "$package/.nupkg.metadata" ] || break
        sleep 0.5
    done
    playwright=("$package/.playwright/node/linux-x64/node" "$package/.playwright/package/cli.js")
    "${playwright[@]}" install --only-shell "$engine"

    # GitHub's image has Chrome, and with it everything Chromium needs.
    if [ "$engine" = chromium ] && ! ldd ~/.cache/ms-playwright/chromium_headless_shell-*/*/chrome-headless-shell | grep 'not found'; then
        return 0
    fi

    # Without this, apt also upgrades the listed packages that GitHub's image already has, and with them three compilers.
    apt_config=$work/apt.conf
    echo 'APT::Get::Upgrade "false";' > "$apt_config"
    # The packages normally take half a minute, but on 2026-12-22 the mirror was so slow that they used up the job's 30
    # minutes. Each try gets 4 minutes, and after the first one Azure's mirror is dropped for Ubuntu's own; apt keeps what
    # it has already downloaded. The whole installer runs as root because `timeout` can't stop a root apt-get otherwise.
    for try in 1 2 3; do
        if sudo APT_CONFIG="$apt_config" timeout --kill-after=15 240 "${playwright[@]}" install-deps "$engine"; then
            return 0
        fi
        echo "Installing the browser's system packages failed or took over 4 minutes (try $try of 3)." >&2
        # apt-get can outlive the shell that `timeout` stopped, and would hold the lock the next try needs.
        sudo pkill -x apt-get || true
        for _ in {1..20}; do
            pgrep -x apt-get > /dev/null || break
            sleep 1
        done
        sudo pkill -KILL -x apt-get || true
        sudo dpkg --configure -a || true
        if [ -f "$mirrors" ] && grep -q '://archive\.ubuntu\.com' "$mirrors"; then
            sudo sed -i '/azure\.archive/d' "$mirrors"
        fi
    done
    return 1
}

# Waits for the downloads. Their output only matters when they failed.
finish_preparing() {
    local since=$SECONDS
    [ "$ci" = true ] || return 0
    wait "$preparing" || { cat "$work/prepare.log" >&2; return 1; }
    echo "The tests waited $((SECONDS - since)) s for the downloads. $(grep -m 1 '^Need to get' "$work/prepare.log" || true)"
}

# Runs built tests without going through MSBuild again, which saves a few seconds each time. Anything after a `--` has to
# stay last.
run_tests() {
    local name=$1 project=$2
    shift 2
    dotnet test "$(dll "$project")" --logger "trx;LogFileName=$name.trx" --results-directory "$results" "$@"
}

run_web_tests() {
    local filter
    if [ -z "$part" ]; then
        run_tests web Web
        return
    fi
    filter=$(part_filter Web) || return 1
    run_tests web Web --filter "$filter"
}

# On CI, up to five failed browser tests are run once more and count as passed if they then pass: on GitHub's runners
# WebKit now and then misses a tap or a page's load event (a different test on most runs on 2026-11-15, none of them
# reproducible here). More failures than that are not a flake and fail at once. Locally and in the deploy gate nothing
# is retried. The retry records a Playwright trace of each test (PLATE_E2E_TRACE_DIR): only there, since tracing every
# test would slow the whole suite.
run_browser_tests() {
    local classes filter mine
    if [ "$ci" = false ]; then
        run_tests browser E2E
        return
    fi
    # Everything that isn't WebKit's belongs to Chromium's jobs, so no test can fall between the two.
    if [ "$engine" = webkit ]; then
        mine="DisplayName~webkit"
    else
        classes=$(part_filter E2E --filter "DisplayName!~webkit") || return 1
        mine="($classes)&DisplayName!~webkit"
    fi
    # One thread for each core of GitHub's runners. Five to eight were no faster (2026-12-24).
    if run_tests browser E2E --filter "$mine" -- xUnit.MaxParallelThreads=4; then
        return 0
    fi
    filter=$(python3 - "$results/browser.trx" <<'PY'
import sys
import xml.etree.ElementTree as ET

try:
    root = ET.parse(sys.argv[1]).getroot()
except (OSError, ET.ParseError):
    sys.exit(1)
results = (r for r in root.iter() if r.tag.rpartition("}")[2] == "UnitTestResult")
failed = sorted({r.get("testName", "").split("(")[0] for r in results if r.get("outcome") == "Failed"} - {""})
if not 0 < len(failed) <= 5:
    sys.exit(1)
print("|".join("FullyQualifiedName=" + name for name in failed))
PY
    ) || { echo "The failed tests can't be retried: none or more than five failed, or there is no result file." >&2; return 1; }
    echo "Retrying once: ${filter//FullyQualifiedName=/}"
    PLATE_E2E_TRACE_DIR="$results/traces" run_tests retry E2E --filter "($filter)&$mine" -- xUnit.MaxParallelThreads=4
}

# The integration and browser tests start Postgres through Testcontainers; without Docker every one of them fails.
docker info > /dev/null 2>&1 || { echo "Docker isn't running. Start Docker Desktop and run the checks again." >&2; exit 1; }

if [ "$ci" = true ]; then
    prepare > "$work/prepare.log" 2>&1 &
    preparing=$!
fi
if [ "${projects[0]}" = Core ]; then
    node --test tests/js/*.test.cjs
fi
for name in "${projects[@]}"; do
    dotnet restore "$(project "$name")"
    # Compiler and analyzer warnings fail the checks; NuGet's audit warnings (NU1901-NU1904) don't, so an advisory
    # published for a package doesn't block an unrelated deploy. GitHub's dependency check reports those.
    dotnet build "$(project "$name")" --configuration Release --no-restore -warnaserror -warnnotaserror:NU1901,NU1902,NU1903,NU1904
    case "$name" in
        Core) run_tests core Core ;;
        Web)
            finish_preparing
            run_web_tests
            ;;
        E2E)
            finish_preparing
            if [ "$browser_deps" = true ]; then
                pwsh "$(dirname "$(dll E2E)")/playwright.ps1" install --with-deps chromium webkit
            fi
            run_browser_tests
            ;;
    esac
done
