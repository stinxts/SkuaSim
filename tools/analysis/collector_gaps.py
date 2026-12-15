"""Read-only audit of a gamedata.json copy: where the Collector misses or misfiles data.

Usage: python -I tools/analysis/collector_gaps.py <copy of gamedata.json> [section]
Never point it at the live file while a Collector may be writing it; it never writes anything.
Sections: mana (default), vitals, auras.
"""
import json
import sys


def load(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def skills_by_ref(cls):
    return {s.get("Ref"): s for s in cls.get("Skills") or [] if s.get("Ref")}


def mana(g):
    rows = []
    for name, cls in sorted(g["Classes"].items()):
        uses = ((cls.get("SkillCombat") or {}).get("ByActRef")) or {}
        m = cls.get("Mana") or {}
        causes = m.get("ByCause") or {}
        sk = skills_by_ref(cls)
        for ref, u in uses.items():
            n = u.get("Uses", 0)
            if n < 10:
                continue
            b = causes.get("cast:" + ref)
            s = sk.get(ref, {})
            rows.append((name, ref, s.get("Name", "?"), s.get("MpCost"), s.get("TargetType"), n,
                         b["Samples"] if b else 0, round(b["DeltaSum"] / b["Samples"], 1) if b and b["Samples"] else None))
        print(f"{name}: obs={m.get('Observations', 0)} unpaired={m.get('Unpaired', 0)} endedAtMax={m.get('EndedAtMax', 0)} "
              f"mixed={(causes.get('mixed') or {}).get('Samples', 0)} causes={len(causes)}")
    print("\nclass | ref | name | mpCost | target | uses | manaSamples | avgDelta")
    for r in rows:
        if r[6] == 0 or r[6] * 5 < r[5]:
            print(" | ".join(str(x) for x in r))


def vitals(g):
    for name, cls in sorted(g["Classes"].items()):
        v = cls.get("Vitals") or {}
        tot_g = tot_u = 0
        for cause, b in (v.get("HpByCause") or {}).items():
            tot_g += b.get("Gains", 0)
            tot_u += b.get("Unexplained", 0)
            if b.get("Unexplained", 0) > b.get("Samples", 0):
                print(f"  {name} {cause}: samples={b.get('Samples')} gains={b.get('Gains')} gainSum={b.get('GainSum')} "
                      f"unexplained={b.get('Unexplained')} uGains={b.get('UnexplainedGains')} uLosses={b.get('UnexplainedLosses')}")


def auras(g):
    for name, cls in sorted(g["Classes"].items()):
        passives = {p.get("Name") for p in cls.get("Passives") or []}
        for key, a in (cls.get("OwnAuras") or {}).items():
            aura, _, target = key.rpartition("@")
            if target == "unknown" and aura not in passives:
                print(f"{name} | {aura} | applied={a.get('Applied')}")


if __name__ == "__main__":
    data = load(sys.argv[1])
    {"mana": mana, "vitals": vitals, "auras": auras}[sys.argv[2] if len(sys.argv) > 2 else "mana"](data)
