#!/usr/bin/env bash
# TEMPORARY standalone repro (never merge): the same SQL++ statement on unchanged data returns
# different rows from run to run. Plain SQL++ over the query REST API; no SDK, no EF.
#
# Usage: tpc-repro.sh <query-host> [runs]
set -euo pipefail
HOST=$1
RUNS=${2:-50}
AUTH=Administrator:password
B=default
S=repro

q() { # statement [extra JSON params]
  local body extra=${2:-}
  [ -n "$extra" ] || extra='{}'
  body=$(jq -n --arg s "$1" --argjson extra "$extra" '{statement: $s, scan_consistency: "request_plus"} + $extra')
  curl -sS -u "$AUTH" -H 'Content-Type: application/json' "http://$HOST:8093/query/service" -d "$body"
}
ok() { local r; r=$(q "$@"); [ "$(jq -r .status <<<"$r")" = success ] || { echo "FAILED: $1"; echo "$r"; exit 1; }; }

echo "server: $(curl -sS -u "$AUTH" "http://$HOST:8091/pools" | jq -r .implementationVersion)"

ok "CREATE SCOPE $B.$S IF NOT EXISTS"
for c in Gears Officers Cities CitiesCopy; do ok "CREATE COLLECTION $B.$S.$c IF NOT EXISTS"; done
sleep 5
for c in Gears Officers Cities CitiesCopy; do
  for i in 1 2 3 4 5 6 7 8 9 10; do
    r=$(q "CREATE PRIMARY INDEX IF NOT EXISTS ON $B.$S.$c")
    [ "$(jq -r .status <<<"$r")" = success ] && break
    sleep 3
  done
done

ok "UPSERT INTO $B.$S.Cities (KEY, VALUE) VALUES
  ('Ephyra',  {'Name':'Ephyra',  'Nation':'Tyrus'}),
  ('Hanover', {'Name':'Hanover', 'Nation':null}),
  ('Jacinto', {'Name':'Jacinto', 'Nation':'Tyrus'}),
  ('Unknown', {'Name':'Unknown', 'Nation':null})"
ok "UPSERT INTO $B.$S.CitiesCopy (KEY k, VALUE v) SELECT META(c).id AS k, c AS v FROM $B.$S.Cities AS c"
ok "UPSERT INTO $B.$S.Gears (KEY, VALUE) VALUES
  ('Cole Train_1', {'Nickname':'Cole Train', 'FullName':'Augustus Cole',    'AssignedCityName':'Jacinto', 'CityOfBirthName':'Hanover'}),
  ('Dom_1',        {'Nickname':'Dom',        'FullName':'Dominic Santiago', 'AssignedCityName':'Ephyra',  'CityOfBirthName':'Ephyra'}),
  ('Paduk_2',      {'Nickname':'Paduk',      'FullName':'Garron Paduk',     'AssignedCityName':'Unknown', 'CityOfBirthName':'Unknown'})"
ok "UPSERT INTO $B.$S.Officers (KEY, VALUE) VALUES
  ('Baird_1',  {'Nickname':'Baird',  'FullName':'Damon Baird',  'AssignedCityName':'Jacinto', 'CityOfBirthName':'Unknown'}),
  ('Marcus_1', {'Nickname':'Marcus', 'FullName':'Marcus Fenix', 'AssignedCityName':null,      'CityOfBirthName':'Jacinto'})"

# $1 = select list, $2 = keyspace for d1, $3 = WHERE predicate on the chosen city
stmt() {
  cat <<SQL
SELECT ${HINT:-}$1
FROM (
    SELECT d.Nickname, d.AssignedCityName, d.CityOfBirthName, d.FullName FROM $B.$S.Gears AS d
    UNION ALL
    SELECT d0.Nickname, d0.AssignedCityName, d0.CityOfBirthName, d0.FullName FROM $B.$S.Officers AS d0
) AS u
LEFT JOIN $B.$S.$2 AS d1 ${4:-} ON u.AssignedCityName = d1.Name
INNER JOIN $B.$S.Cities AS d2 ${D2HINT:-} ON u.CityOfBirthName = d2.Name
WHERE $3
SQL
}
TRIVIAL_WHERE="CASE WHEN d1.Name IS NOT NULL THEN d1.Name ELSE d2.Name END <> 'Ephyra'"
SAMETYPE_WHERE="CASE WHEN d1.Name IS NOT NULL THEN d1.Nation ELSE d2.Nation END = 'Tyrus'"

# label, statement, extra params, correct result
run() {
  local label=$1 s=$2 extra=$3 want=$4 tally
  tally=$(for _ in $(seq "$RUNS"); do
    q "$s" "$extra" | jq -c 'if .status == "success" then [.results[].Nickname] | sort else "ERROR " + (.errors | tostring) end'
  done | sort | uniq -c | sort -rn)
  echo "--- $label  (correct: $want)"
  echo "$tally" | sed 's/^/    /'
  echo "    plan operators: $(q "EXPLAIN $s" "$extra" | jq -c '[.. | objects | select(has("#operator")) | .["#operator"] + (if .cache_result then "(cache_result)" else "" end)]')"
}

T_OK='["Baird","Cole Train","Marcus","Paduk"]'
S_OK='["Baird","Cole Train","Dom","Marcus"]'
NONE='{}'
P1='{"max_parallelism":1}'
NOCBO='{"use_cbo":false}'

echo "=== $RUNS runs per case"
run "trivial,  USE NL on d1"  "$(stmt u.Nickname Cities "$TRIVIAL_WHERE" 'USE NL')"               "$NONE" "$T_OK"
run "sameType, USE NL on d1"  "$(stmt 'u.Nickname, u.FullName' Cities "$SAMETYPE_WHERE" 'USE NL')" "$NONE" "$S_OK"
run "trivial,  USE HASH(probe) on d1"  "$(stmt u.Nickname Cities "$TRIVIAL_WHERE" 'USE HASH(probe)')" "$NONE" "$T_OK"
for h in "/*+ JOIN_ORDER(d2, u, d1) USE_NL(u) USE_NL(d1) */ " "/*+ JOIN_ORDER(d2, u, d1) */ " "/*+ ORDERED */ "; do
  HINT=$h run "trivial,  hint $h"  "$(HINT=$h stmt u.Nickname Cities "$TRIVIAL_WHERE")" "$NONE" "$T_OK"
  HINT=$h run "sameType, hint $h"  "$(HINT=$h stmt 'u.Nickname, u.FullName' Cities "$SAMETYPE_WHERE")" "$NONE" "$S_OK"
  echo "=== EXPLAIN, trivial, hint $h"
  q "EXPLAIN $(HINT=$h stmt u.Nickname Cities "$TRIVIAL_WHERE")" | jq -c .results
done
run "trivial,  USE NL on d2"  "$(D2HINT='USE NL' stmt u.Nickname Cities "$TRIVIAL_WHERE")" "$NONE" "$T_OK"
echo "=== EXPLAIN, trivial, USE NL on d1"
q "EXPLAIN $(stmt u.Nickname Cities "$TRIVIAL_WHERE" 'USE NL')" | jq -c .results
echo "=== EXPLAIN, trivial, default, before statistics"
q "EXPLAIN $(stmt u.Nickname Cities "$TRIVIAL_WHERE")" | jq -c .results
for case in "default|$NONE" "max_parallelism=1|$P1" "use_cbo=false|$NOCBO"; do
  name=${case%%|*}; extra=${case#*|}
  run "trivial,  $name"                    "$(stmt u.Nickname Cities "$TRIVIAL_WHERE")"               "$extra" "$T_OK"
  run "sameType, $name"                    "$(stmt 'u.Nickname, u.FullName' Cities "$SAMETYPE_WHERE")" "$extra" "$S_OK"
  run "trivial,  $name, d1 on a copy"      "$(stmt u.Nickname CitiesCopy "$TRIVIAL_WHERE")"           "$extra" "$T_OK"
  run "sameType, $name, d1 on a copy"      "$(stmt 'u.Nickname, u.FullName' CitiesCopy "$SAMETYPE_WHERE")" "$extra" "$S_OK"
done

# Last: statistics change the optimizer's plan for every later run.
for c in Gears Officers Cities CitiesCopy; do ok "UPDATE STATISTICS FOR $B.$S.$c INDEX ALL"; done
ok "UPDATE STATISTICS FOR $B.$S.Cities(Name)"
run "trivial,  after UPDATE STATISTICS"  "$(stmt u.Nickname Cities "$TRIVIAL_WHERE")"               "$NONE" "$T_OK"
run "sameType, after UPDATE STATISTICS"  "$(stmt 'u.Nickname, u.FullName' Cities "$SAMETYPE_WHERE")" "$NONE" "$S_OK"

echo "=== EXPLAIN, trivial, default"
q "EXPLAIN $(stmt u.Nickname Cities "$TRIVIAL_WHERE")" | jq -c .results
