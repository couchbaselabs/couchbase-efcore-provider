#!/usr/bin/env bash
# TEMPORARY (never merge): does querying a node while the collections are empty make that node
# keep the bad plan after the data is inserted?
# Usage: warm-repro.sh <comma-separated node hosts> [runs]
set -euo pipefail
IFS=, read -r -a NODES <<<"$1"
RUNS=${2:-50}
AUTH=Administrator:password
B=default

q() { # node statement [extra JSON params]
  local extra=${3:-}
  [ -n "$extra" ] || extra='{}'
  curl -sS -u "$AUTH" -H 'Content-Type: application/json' "http://$1:8093/query/service" \
    -d "$(jq -n --arg s "$2" --argjson extra "$extra" '{statement: $s, scan_consistency: "request_plus"} + $extra')"
}
ok() { local r; r=$(q "${NODES[0]}" "$1"); [ "$(jq -r .status <<<"$r")" = success ] || { echo "FAILED: $1"; echo "$r"; exit 1; }; }
retry() { local r; for _ in $(seq 20); do r=$(q "${NODES[0]}" "$1"); [ "$(jq -r .status <<<"$r")" = success ] && return; sleep 3; done; echo "FAILED: $1"; echo "$r"; exit 1; }

stmt() { # scope, select list, where  (one line)
  echo "SELECT $2 FROM (SELECT d.Nickname, d.AssignedCityName, d.CityOfBirthName, d.FullName FROM $B.$1.Gears AS d UNION ALL SELECT d0.Nickname, d0.AssignedCityName, d0.CityOfBirthName, d0.FullName FROM $B.$1.Officers AS d0) AS u LEFT JOIN $B.$1.Cities AS d1 ON u.AssignedCityName = d1.Name INNER JOIN $B.$1.Cities AS d2 ON u.CityOfBirthName = d2.Name WHERE $3"
}
TW="CASE WHEN d1.Name IS NOT NULL THEN d1.Name ELSE d2.Name END <> 'Ephyra'"
SW="CASE WHEN d1.Name IS NOT NULL THEN d1.Nation ELSE d2.Nation END = 'Tyrus'"

plan_summary() {
  jq -c '[.results[0].plan | .. | objects | select(has("#operator")) | select(.["#operator"] | test("Join|Filter"))
          | .["#operator"] + (if .filter or .condition then "+WHERE" else "" end)] + ["card=" + (.results[0].cardinality | tostring)]'
}

setup() { # scope
  ok "CREATE SCOPE $B.$1 IF NOT EXISTS"
  for c in Gears Officers Cities; do ok "CREATE COLLECTION $B.$1.$c IF NOT EXISTS"; done
  sleep 5
  for c in Gears Officers Cities; do retry "CREATE PRIMARY INDEX IF NOT EXISTS ON $B.$1.$c"; done
  for c in Gears Officers; do for k in AssignedCityName CityOfBirthName; do retry "CREATE INDEX ix_$k IF NOT EXISTS ON $B.$1.$c($k)"; done; done
}

load() { # scope
  ok "UPSERT INTO $B.$1.Cities (KEY, VALUE) VALUES
    ('Ephyra',  {'Name':'Ephyra',  'Nation':'Tyrus'}), ('Hanover', {'Name':'Hanover', 'Nation':null}),
    ('Jacinto', {'Name':'Jacinto', 'Nation':'Tyrus'}), ('Unknown', {'Name':'Unknown', 'Nation':null})"
  ok "UPSERT INTO $B.$1.Gears (KEY, VALUE) VALUES
    ('Cole Train_1', {'Nickname':'Cole Train', 'FullName':'Augustus Cole',    'AssignedCityName':'Jacinto', 'CityOfBirthName':'Hanover'}),
    ('Dom_1',        {'Nickname':'Dom',        'FullName':'Dominic Santiago', 'AssignedCityName':'Ephyra',  'CityOfBirthName':'Ephyra'}),
    ('Paduk_2',      {'Nickname':'Paduk',      'FullName':'Garron Paduk',     'AssignedCityName':'Unknown', 'CityOfBirthName':'Unknown'})"
  ok "UPSERT INTO $B.$1.Officers (KEY, VALUE) VALUES
    ('Baird_1',  {'Nickname':'Baird',  'FullName':'Damon Baird',  'AssignedCityName':'Jacinto', 'CityOfBirthName':'Unknown'}),
    ('Marcus_1', {'Nickname':'Marcus', 'FullName':'Marcus Fenix', 'AssignedCityName':null,      'CityOfBirthName':'Jacinto'})"
}

cache() { # scope
  q "${NODES[0]}" "SELECT c.node, c.\`keyspace\`, c.docCount, ARRAY {i.indexName, 'numItems': i.indexStats[0].numItems} FOR i IN c.indexes END AS ix FROM system:dictionary_cache AS c WHERE c.\`scope\` = '$1' ORDER BY c.node, c.\`keyspace\`" | jq -c '.results[]?' | sed 's/^/    cache: /'
}

per_node() { # scope
  for n in "${NODES[@]}"; do
    for c in "trivial|u.Nickname|$TW" "sameType|u.Nickname, u.FullName|$SW"; do
      IFS='|' read -r name sel where <<<"$c"
      s=$(stmt "$1" "$sel" "$where")
      tally=$(for _ in $(seq "$RUNS"); do
        q "$n" "$s" | jq -c 'if .status == "success" then [.results[].Nickname] | sort | map(.[0:2]) | join(",") else "ERROR" end'
      done | sort | uniq -c | sort -rn | tr -s ' ' | tr '\n' ';')
      echo "  node $n $name: $tally plan: $(q "$n" "EXPLAIN $s" | plan_summary)"
    done
  done
}

echo "server: $(curl -sS -u "$AUTH" "http://${NODES[0]}:8091/pools" | jq -r .implementationVersion); nodes: ${NODES[*]}"
echo "correct: trivial = Ba,Co,Ma,Pa (no Dom); sameType = Ba,Co,Do,Ma (no Paduk)"

warm() { # scope node: run the statements, and a scan of each collection, on that node while empty
  for c in Gears Officers Cities; do q "$2" "SELECT RAW COUNT(*) FROM $B.$1.$c" >/dev/null; done
  q "$2" "$(stmt "$1" u.Nickname "$TW")" >/dev/null
  q "$2" "$(stmt "$1" 'u.Nickname, u.FullName' "$SW")" >/dev/null
}

echo "=== W0. no queries before the data (control)"
setup w0; load w0; cache w0; per_node w0

echo "=== W1. the statements run on EVERY node while the collections are empty, then the data"
setup w1; for n in "${NODES[@]}"; do warm w1 "$n"; done; cache w1; load w1; cache w1; per_node w1

echo "=== X1. W1 state, then UPDATE STATISTICS ... INDEX ALL on each collection"
setup x1; for n in "${NODES[@]}"; do warm x1 "$n"; done; load x1
for c in Gears Officers Cities; do ok "UPDATE STATISTICS FOR $B.x1.$c INDEX ALL"; done
cache x1; per_node x1

echo "=== X2. W1 state, then UPDATE STATISTICS ... DELETE ALL on each collection"
setup x2; for n in "${NODES[@]}"; do warm x2 "$n"; done; load x2
for c in Gears Officers Cities; do ok "UPDATE STATISTICS FOR $B.x2.$c DELETE ALL"; done
cache x2; per_node x2
