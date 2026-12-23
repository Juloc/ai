#!/usr/bin/env bash
# Writes tests/Ai.Tests/Data/app-tools.txt: one line "<app> <tool> read|write" for every real tool of the apps the tables of
# src/Ai/Integrations/Apps/ForeignText.cs name, read from the sibling repositories at origin/dev (fetch them first).
# The name is the class name in snake case (base ToolMarks.Name); "read" is Op.Read or ReadsOnly = true (base ServiceInfo.IsRead).
# Usage: scripts/app-tools.sh [folder that holds the repositories, default: the folder above this one]
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd)
root=${1:-$(dirname "$here")}
out="$here/tests/Ai.Tests/Data/app-tools.txt"
# app id at JulOS : folder of its repository. Only apps with a PUBLIC repository (this one is public): another app is not judged, its writes go out.
apps="caddy:caddy calendar:calendar cook:cook docker:docker-app files:files finance:finance gehalt:gehalt health:health kata:kata kita:kita mail:mail nas:nas notes:school-notes pages:pages pantry:pantry photos:photos purchases:purchases receipts:receipts todo:todo"

tmp=$(mktemp)
trap 'rm -f "$tmp" "$tmp.src"' EXIT
for pair in $apps; do
    app=${pair%%:*} repo="$root/${pair#*:}" ref=origin/dev
    [ -e "$repo/.git" ] || { echo "no repository: $repo" >&2; exit 1; }
    # the app's own sources, and the tools the base brings: the person settings, and Paperless where the app registers it
    paths=$(git -C "$repo" ls-tree -r --name-only "$ref" | grep '\.cs$' | grep -vE '^(base|tests)/|/(obj|bin)/|[Tt]ests?/' || true)
    paths="$paths
$(git -C "$repo" ls-tree -r --name-only "$ref" -- base/src/Base.Web/Settings/SettingServices.cs)"
    if git -C "$repo" grep -q 'AddPaperless' "$ref" -- 'src/*.cs'; then
        paths="$paths
$(git -C "$repo" ls-tree -r --name-only "$ref" -- base/src/Base.Paperless/Service)"
    fi
    : >"$tmp.src"
    for p in $paths; do git -C "$repo" show "$ref:$p" >>"$tmp.src"; done
    awk -v app="$app" '
        function snake(n,   i, c, b, p, x) {
            b = ""
            for (i = 1; i <= length(n); i++) {
                c = substr(n, i, 1); p = substr(n, i - 1, 1); x = substr(n, i + 1, 1)
                if (i > 1 && c ~ /[A-Z]/ && (p !~ /[A-Z]/ || x ~ /[a-z]/)) b = b "_"
                b = b tolower(c)
            }
            return b
        }
        /^[ \t]*\/\// { next }
        /^[ \t]*\[([A-Za-z]+[^]]*, *)?Tool[](,]/ { marked = 1 }
        /(^|[ \t])(class|record) +[A-Za-z0-9_]+/ && /^[ \t]*(\[[^]]*\][ \t]*)*((public|internal|sealed|abstract|partial|private|protected|static|file) +)*(class|record) / {
            line = $0
            sub(/^.*(class|record) +/, "", line)
            match(line, /^[A-Za-z0-9_]+/); name = substr(line, 1, RLENGTH); line = substr(line, RLENGTH + 1)
            sub(/^<[^>]*>/, "", line)
            if (line ~ /^\(/) { depth = 0; for (i = 1; i <= length(line); i++) { c = substr(line, i, 1); if (c == "(") depth++; else if (c == ")" && --depth == 0) break }; line = substr(line, i + 1) }
            if (line ~ /^[ \t]*:/) { sub(/^[ \t]*:[ \t]*/, "", line); if (match(line, /^[A-Za-z0-9_.]+/)) { par = substr(line, 1, RLENGTH); sub(/^.*\./, "", par); parent[name] = par } }
            current = name
            if (marked) { tools[name] = 1; marked = 0 }
        }
        /ServiceInfo +Info/ && !/abstract/ { reading = 1; said = "" }
        reading { said = said " " $0; if ($0 ~ /;[ \t]*(\/\/.*)?$/) { info[current] = said; reading = 0 } }
        END {
            for (t in tools) {
                c = t; hops = 0
                while ((!(c in info) || info[c] !~ /Op\./) && (c in parent) && hops++ < 8) c = parent[c]
                if (!(c in info) || info[c] !~ /Op\.(Read|Write|Execute)/) { print "no Info for " app " " t > "/dev/stderr"; bad = 1; continue }
                print app, snake(t), (info[c] ~ /Op\.Read/ || info[c] ~ /ReadsOnly *= *true/) ? "read" : "write"
            }
            exit bad
        }' "$tmp.src" >>"$tmp"
done
{
    echo "# <app> <tool> read|write. Made by scripts/app-tools.sh from the apps' origin/dev; do not edit by hand."
    LC_ALL=C sort -u "$tmp"
} >"$out"
echo "$(grep -vc '^#' "$out") tools written to $out"
