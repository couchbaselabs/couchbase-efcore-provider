#!/usr/bin/env bash
# TEMPORARY (never merge): per-query-node probe of the dropped-WHERE plan on 8.0.x.
# Usage: per-node.sh <comma-separated node hosts> [runs]
set -euo pipefail
IFS=, read -r -a NODES <<<"$1"
RUNS=${2:-50}
AUTH=Administrator:password
B=default
H=TPCGearsOfWarQueryTest   # the scope the spec-test harness created
R=repro2                   # standalone copy, built like the harness built H

q() { # node statement [extra JSON params]
  local extra=${3:-}
  [ -n "$extra" ] || extra='{}'
  curl -sS -u "$AUTH" -H 'Content-Type: application/json' "http://$1:8093/query/service" \
    -d "$(jq -n --arg s "$2" --argjson extra "$extra" '{statement: $s, scan_consistency: "request_plus"} + $extra')"
}
ok() { local r; r=$(q "${NODES[0]}" "$1"); [ "$(jq -r .status <<<"$r")" = success ] || { echo "FAILED: $1"; echo "$r"; exit 1; }; }

echo "server: $(curl -sS -u "$AUTH" "http://${NODES[0]}:8091/pools" | jq -r .implementationVersion)"
echo "nodes: ${NODES[*]}"

echo "=== harness indexes in $H (Gears, Officers, Cities)"
q "${NODES[0]}" "SELECT keyspace_id, name, is_primary, index_key, \`condition\`, state FROM system:indexes
  WHERE bucket_id = '$B' AND scope_id = '$H' AND keyspace_id IN ['Gears','Officers','Cities'] ORDER BY keyspace_id, name" | jq -c '.results[]'

echo "=== harness optimizer statistics (system:dictionary) for $H"
q "${NODES[0]}" "SELECT d.* FROM system:dictionary AS d WHERE d.\`scope\` = '$H'" | jq -c '.results[] | {keyspace, docCount, avgDocSize, distributionKeys, indexes: [.indexes[]? | {indexName, keyCount: .indexStats.keyCount? }]}' 2>/dev/null || true
q "${NODES[0]}" "SELECT d.* FROM system:dictionary AS d WHERE d.\`scope\` = '$H' LIMIT 3" | jq -c '.results' | cut -c1-3000

stmt() { # scope, select list, where
  cat <<SQL
SELECT $2
FROM (
    SELECT d.Nickname, d.AssignedCityName, d.CityOfBirthName, d.FullName FROM $B.$1.Gears AS d
    UNION ALL
    SELECT d0.Nickname, d0.AssignedCityName, d0.CityOfBirthName, d0.FullName FROM $B.$1.Officers AS d0
) AS u
LEFT JOIN $B.$1.Cities AS d1 ON u.AssignedCityName = d1.Name
INNER JOIN $B.$1.Cities AS d2 ON u.CityOfBirthName = d2.Name
WHERE $3
SQL
}
TW="CASE WHEN d1.Name IS NOT NULL THEN d1.Name ELSE d2.Name END <> 'Ephyra'"
SW="CASE WHEN d1.Name IS NOT NULL THEN d1.Nation ELSE d2.Nation END = 'Tyrus'"

plan_summary() { # explain JSON -> join operators and whether the WHERE is on one
  jq -c '[.results[0].plan | .. | objects | select(has("#operator")) | select(.["#operator"] | test("Join|Filter|ExpressionScan"))
          | .["#operator"] + "(" + ((.as // .alias // (.build_aliases // [] | join(","))) | tostring) + ")" + (if .filter or .condition then "+WHERE" else "" end)]
          + ["card=" + (.results[0].cardinality | tostring)]'
}

per_node() { # label scope
  for n in "${NODES[@]}"; do
    for c in "trivial|u.Nickname|$TW" "sameType|u.Nickname, u.FullName|$SW"; do
      IFS='|' read -r name sel where <<<"$c"
      s=$(stmt "$2" "$sel" "$where")
      tally=$(for _ in $(seq "$RUNS"); do
        q "$n" "$s" | jq -c 'if .status == "success" then [.results[].Nickname] | sort else "ERROR" end'
      done | sort | uniq -c | sort -rn | tr -s ' ' | tr '\n' ';')
      echo "  [$1] node $n $name: $tally"
      echo "      plan: $(q "$n" "EXPLAIN $s" | plan_summary)"
    done
  done
}

echo "=== A. harness scope $H, $RUNS runs per node (correct: trivial without Dom; sameType without Paduk)"
per_node harness "$H"

cache() { echo "  dictionary cache for $1: $(q "${NODES[0]}" "SELECT c.node, c.\`keyspace\`, c.docCount FROM system:dictionary_cache AS c WHERE c.\`scope\` = '$1' AND c.\`keyspace\` IN ['Gears','Officers','Cities'] ORDER BY c.node, c.\`keyspace\`" | jq -c '.results // .errors')"; }
cache "$H"
echo "=== A2. harness scope: discriminators per node"
for n in "${NODES[@]}"; do
  base=$(stmt "$H" u.Nickname "$TW")
  for v in "same text|$base|{}" "text + comment|$base /* x */|{}" "use_cbo=false|$base|{\"use_cbo\":false}"; do
    IFS='|' read -r name s extra <<<"$v"
    echo "  node $n $name: $(q "$n" "$s" "$extra" | jq -c '[.results[].Nickname] | sort') plan: $(q "$n" "EXPLAIN $s" "$extra" | plan_summary)"
  done
  echo "  node $n prepareds: $(q "$n" "SELECT p.name, p.node, p.uses, SUBSTR(p.statement, 0, 60) AS stmt FROM system:prepareds AS p" | jq -c '.results | length') entries"
done
echo "  prepareds mentioning Cities: $(q "${NODES[0]}" "SELECT p.node, p.name, p.uses, p.encoded_plan IS NOT MISSING AS has_plan, SUBSTR(p.statement, 0, 120) AS stmt FROM system:prepareds AS p WHERE CONTAINS(p.statement, 'Cities')" | jq -c '.results')" | cut -c1-3000
echo "  full dictionary cache, harness, Cities:"
q "${NODES[0]}" "SELECT c.* FROM system:dictionary_cache AS c WHERE c.\`scope\` = '$H' AND c.\`keyspace\` = 'Cities'" | jq -c '.results[]' | cut -c1-1500
echo "  query settings per node:"
for n in "${NODES[@]}"; do echo "    $n: $(curl -sS -u "$AUTH" "http://$n:8093/admin/settings" | jq -c '{"use-cbo", "n1ql-feat-ctrl", "plan-cache"}' 2>/dev/null)"; done

exit 0
echo "=== B. standalone scope $R: copy the harness's index definitions onto empty collections, then copy the documents"
ok "CREATE SCOPE $B.$R IF NOT EXISTS"
for c in Gears Officers Cities; do ok "CREATE COLLECTION $B.$R.$c IF NOT EXISTS"; done
sleep 5
q "${NODES[0]}" "SELECT keyspace_id, name, is_primary, index_key, \`condition\` FROM system:indexes
  WHERE bucket_id = '$B' AND scope_id = '$H' AND keyspace_id IN ['Gears','Officers','Cities']" | jq -c '.results[]' |
while read -r ix; do
  ks=$(jq -r .keyspace_id <<<"$ix")
  if [ "$(jq -r '.is_primary // false' <<<"$ix")" = true ]; then
    s="CREATE PRIMARY INDEX IF NOT EXISTS ON $B.$R.$ks"
  else
    s="CREATE INDEX \`$(jq -r .name <<<"$ix")\` IF NOT EXISTS ON $B.$R.$ks($(jq -r '.index_key | join(", ")' <<<"$ix"))$(jq -r 'if .condition then " WHERE " + .condition else "" end' <<<"$ix")"
  fi
  echo "  $s"
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    r=$(q "${NODES[0]}" "$s"); [ "$(jq -r .status <<<"$r")" = success ] && break
    echo "    retry: $(jq -c .errors <<<"$r" | cut -c1-200)"; sleep 3
  done
done
for c in Gears Officers Cities; do ok "UPSERT INTO $B.$R.$c (KEY k, VALUE v) SELECT META(x).id AS k, x AS v FROM $B.$H.$c AS x"; done
echo "  documents: $(q "${NODES[0]}" "SELECT RAW [(SELECT RAW COUNT(*) FROM $B.$R.Gears)[0], (SELECT RAW COUNT(*) FROM $B.$R.Officers)[0], (SELECT RAW COUNT(*) FROM $B.$R.Cities)[0]]" | jq -c '.results[0]')"
echo "  statistics: $(q "${NODES[0]}" "SELECT d.\`keyspace\`, d.docCount FROM system:dictionary AS d WHERE d.\`scope\` = '$R'" | jq -c .results)"
cache "$R"
per_node standalone "$R"

echo "=== C. scope $R after UPDATE STATISTICS"
for c in Gears Officers Cities; do ok "UPDATE STATISTICS FOR $B.$R.$c INDEX ALL"; done
per_node after-stats "$R"

echo "=== D. scope repro3: same indexes; UPDATE STATISTICS while the collections are empty; then the documents"
R3=repro3
ok "CREATE SCOPE $B.$R3 IF NOT EXISTS"
for c in Gears Officers Cities; do ok "CREATE COLLECTION $B.$R3.$c IF NOT EXISTS"; done
sleep 5
for c in Gears Officers Cities; do
  for _ in 1 2 3 4 5 6 7 8 9 10; do r=$(q "${NODES[0]}" "CREATE PRIMARY INDEX IF NOT EXISTS ON $B.$R3.$c"); [ "$(jq -r .status <<<"$r")" = success ] && break; sleep 3; done
done
for c in Gears Officers; do for k in AssignedCityName CityOfBirthName; do
  for _ in 1 2 3 4 5 6 7 8 9 10; do r=$(q "${NODES[0]}" "CREATE INDEX ix_$k IF NOT EXISTS ON $B.$R3.$c($k)"); [ "$(jq -r .status <<<"$r")" = success ] && break; sleep 3; done
done; done
for c in Gears Officers Cities; do ok "UPDATE STATISTICS FOR $B.$R3.$c INDEX ALL"; done
for c in Gears Officers Cities; do ok "UPSERT INTO $B.$R3.$c (KEY k, VALUE v) SELECT META(x).id AS k, x AS v FROM $B.$H.$c AS x"; done
echo "  statistics: $(q "${NODES[0]}" "SELECT d.\`keyspace\`, d.docCount FROM system:dictionary AS d WHERE d.\`scope\` = '$R3'" | jq -c '.results // .errors')"
cache "$R3"
per_node stats-on-empty "$R3"
cache "$R3"
