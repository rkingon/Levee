"""Every test method a sharded suite lists ran in exactly one of its shards, in each group (a Postgres version, or the CLI's one).

Each shard's folder holds its trx results and group.txt; the rest's also holds listed.txt, the suite's --list-tests.
"""
import glob, os, re, sys
import xml.etree.ElementTree as ET

ran, listed = {}, {}
for shard_dir in glob.glob(f"{sys.argv[1]}/*"):
    group = open(f"{shard_dir}/group.txt").read().strip()
    for path in glob.glob(f"{shard_dir}/*.trx"):
        shard = os.path.basename(path)[: -len(".trx")]
        for m in ET.parse(path).getroot().iter("{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}TestMethod"):
            ran.setdefault(group, {}).setdefault(m.get("className") + "." + m.get("name"), set()).add(shard)
    # Compared by method, on purpose. Shards are cut by FullyQualifiedName, which each case of a theory shares with its method,
    # so no filter splits a method's cases between shards. Cases aren't comparable: a theory whose data isn't enumerated at
    # discovery is listed once and run as each of its rows, and arguments cut short can name two cases alike. The limit: a
    # case that didn't run beside a sibling that did isn't caught here. A theory's listed cases count as their method.
    if os.path.exists(f"{shard_dir}/listed.txt"):
        listed[group] = {re.sub(r"\(.*", "", line.strip()) for line in open(f"{shard_dir}/listed.txt") if line.startswith("    ")}

problems = [] if ran else ["no shard's results found"]
for group in sorted(ran.keys() | listed.keys()):
    runs, tests = ran.get(group, {}), listed.get(group, set())
    problems += [f"{group}: {t} ran in shards {sorted(s)}" for t, s in sorted(runs.items()) if len(s) > 1]
    problems += [f"{group}: {t} ran in no shard" for t in sorted(tests - runs.keys())]
    problems += [f"{group}: {t} ran but wasn't listed" for t in sorted(runs.keys() - tests)]
    if not tests:
        problems.append(f"{group}: no tests listed")
    print(f"{group}: {len(tests)} tests listed, {len(runs)} run across {len({s for v in runs.values() for s in v})} shards")
print("\n".join(problems))
sys.exit(1 if problems else 0)
