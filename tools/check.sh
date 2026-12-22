#!/bin/bash
# The same checks run in CI and before any production deployment.
set -euo pipefail
cd "$(dirname "$0")/.."

# CI puts the browser suite and each half of the Web suite on runners of their own. Without arguments, run the entire
# deployment gate: every test project, one after another. Through the solution, the Web and browser suites ran at once,
# and their per-class databases together filled Docker Desktop's disk ("No space left on device", 2026-11-14 and
# 2026-11-15).
run_js=true
install_browser_deps=false
web_half=""
test_settings=""
retry_failed=false
all=(tests/Plate.Core.Tests tests/Plate.Web.Tests tests/Plate.E2E.Tests)
case "${1:-}" in
    "") set -- "${all[@]}" ;;
    --browser-deps)
        install_browser_deps=true
        set -- "${all[@]}"
        ;;
    --ci-core-web)
        web_half=first
        set -- tests/Plate.Core.Tests tests/Plate.Web.Tests
        ;;
    --ci-web-rest)
        run_js=false
        web_half=second
        set -- tests/Plate.Web.Tests
        ;;
    --ci-browser)
        run_js=false
        install_browser_deps=true
        # GitHub's runners have fewer cores than the three browser test classes that xunit.runner.json runs at once;
        # starved, WebKit dropped taps and ran tests ten times slower, failing a different one on most runs.
        test_settings="xUnit.MaxParallelThreads=2"
        retry_failed=true
        set -- tests/Plate.E2E.Tests
        ;;
    *) echo "Usage: $0 [--browser-deps | --ci-core-web | --ci-web-rest | --ci-browser]" >&2; exit 2 ;;
esac

# CHECK_RESULTS_DIR, when set (CI sets it), receives a .trx result file per test run, and on the browser job the
# Playwright traces of retried tests; CI uploads it when a job fails.
results_dir=${CHECK_RESULTS_DIR:-}

# Prints the filter for one half of the Web tests: every other test class by name, or all the rest. The second half is
# "not in the first" rather than a list of its own, so no test can fall between the two. Taking every other class splits
# the time almost evenly (341 s and 313 s of test time on 2026-12-22).
web_filter() {
    local listed classes op=$1 join=$2
    listed=$(dotnet test tests/Plate.Web.Tests --configuration Release --no-build --no-restore --list-tests) || return 1
    classes=$(sed -nE 's/^ +(Plate\.Web\.Tests\.[A-Za-z0-9_]+)\..*/\1/p' <<< "$listed" | LC_ALL=C sort -u | awk 'NR % 2 == 1')
    [ -n "$classes" ] || { echo "Couldn't list the Web test classes to split them." >&2; return 1; }
    awk -v op="$op" -v join="$join" '{ printf "%sFullyQualifiedName%s%s.", (NR > 1 ? join : ""), op, $0 }' <<< "$classes"
}

# Installs Playwright's browsers and the system packages they need. On CI the packages (222 MB from Ubuntu's mirror)
# normally take half a minute, but on 2026-12-22 the mirror was so slow that they used up the job's 30 minutes. There
# each try gets 4 minutes, and after the first one Azure's mirror is dropped for Ubuntu's own; apt keeps what it has
# already downloaded. The whole installer runs as root because `timeout` can't stop a root apt-get otherwise.
install_browsers() {
    local script=tests/Plate.E2E.Tests/bin/Release/net10.0/playwright.ps1 mirrors=/etc/apt/apt-mirrors.txt try
    if [ "$retry_failed" != true ]; then
        pwsh "$script" install --with-deps chromium webkit
        return
    fi
    pwsh "$script" install chromium webkit
    for try in 1 2 3; do
        if sudo timeout --kill-after=15 240 pwsh "$script" install-deps chromium webkit; then
            return 0
        fi
        echo "Installing the browsers' system packages failed or took over 4 minutes (try $try of 3)." >&2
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

# Runs a project's tests. On CI's browser job, up to five failed tests are run once more and count as passed if they
# then pass: on GitHub's runners WebKit now and then misses a tap or a page's load event (a different test on most
# runs on 2026-11-15, none of them reproducible here). More failures than that are not a flake and fail at once.
# Locally and in the deploy gate nothing is retried. The retry records a Playwright trace of each test
# (PLATE_E2E_TRACE_DIR): only there, since tracing every test would slow the whole suite on runners already short of
# cores.
run_tests() {
    local project=$1 results filter=""
    if [ "$project" = tests/Plate.Web.Tests ] && [ -n "$web_half" ]; then
        if [ "$web_half" = first ]; then filter=$(web_filter '~' '|'); else filter=$(web_filter '!~' '&'); fi || return 1
    fi
    if [ "$retry_failed" != true ]; then
        if [ -n "$results_dir" ]; then
            dotnet test "$project" --configuration Release --no-build --no-restore \
                --logger "trx;LogFileName=$(basename "$project").trx" --results-directory "$results_dir" \
                ${filter:+--filter "$filter"} ${test_settings:+-- $test_settings}
        else
            dotnet test "$project" --configuration Release --no-build --no-restore \
                ${filter:+--filter "$filter"} ${test_settings:+-- $test_settings}
        fi
        return
    fi
    results=${results_dir:-$(mktemp -d)}
    if dotnet test "$project" --configuration Release --no-build --no-restore \
        --logger "trx;LogFileName=first.trx" --results-directory "$results" ${test_settings:+-- $test_settings}; then
        return 0
    fi
    filter=$(python3 - "$results/first.trx" <<'PY'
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
    PLATE_E2E_TRACE_DIR="$results/traces" dotnet test "$project" --configuration Release --no-build --no-restore \
        --filter "$filter" --logger "trx;LogFileName=retry.trx" --results-directory "$results" \
        ${test_settings:+-- $test_settings}
}

# The integration and browser tests start Postgres through Testcontainers; without Docker every one of them fails.
docker info > /dev/null 2>&1 || { echo "Docker isn't running. Start Docker Desktop and run the checks again." >&2; exit 1; }

if [ "$run_js" = true ]; then
    node --test tests/js/*.test.cjs
fi
for project in "$@"; do
    dotnet restore "$project"
    # Compiler and analyzer warnings fail the checks; NuGet's audit warnings (NU1901-NU1904) don't, so an advisory
    # published for a package doesn't block an unrelated deploy. GitHub's dependency check reports those.
    dotnet build "$project" --configuration Release --no-restore -warnaserror -warnnotaserror:NU1901,NU1902,NU1903,NU1904
    if [ "$install_browser_deps" = true ] && [ "$project" = tests/Plate.E2E.Tests ]; then
        install_browsers
    fi
    run_tests "$project"
done
