"""Summarize economy-sim ability traces and game logs (--trace-out / --out)."""

import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
from statistics import mean, median


def load_jsonl(path):
    with open(path, encoding="utf-8") as source:
        return [json.loads(line) for line in source]


def distribution(values):
    return (f"n={len(values)} min={min(values):.2f} median={median(values):.2f} "
            f"mean={mean(values):.2f} max={max(values):.2f}")


def percentile(sorted_values, pct):
    if not sorted_values:
        return 0.0
    idx = min(len(sorted_values) - 1, int(round((len(sorted_values) - 1) * pct)))
    return sorted_values[idx]


def board_rows(decision):
    masks = [(decision[key], char) for key, char in zip(
        ("redMask", "blueMask", "blockedMask", "voidMask"), "RBX#")]
    return ["".join(next((char for mask, char in masks if mask & (1 << (y * 7 + x))), ".")
                    for x in range(7)) for y in range(7)]


def chosen_candidate(decision):
    action = decision.get("chosenAction")
    if not action:
        return None
    kind = action["kind"]
    if kind == "Move":
        move = action["move"]
        return next(c for c in decision["candidates"] if c["kind"] == "SuperJump"
                    and c["source"] == move["fromY"] * 7 + move["fromX"]
                    and c["target"] == move["toY"] * 7 + move["toX"])
    return next(c for c in decision["candidates"] if c["kind"] == kind and c["level"] == action["level"]
                and (kind == "DoubleMove" or c.get("target") == action["y"] * 7 + action["x"]))


def ordered_counts(counter):
    return {f"{k[0]} {k[1]}": v for k, v in sorted(counter.items())}


def summarize_trace(rows, near_cap, late_empty):
    credits, verified, cast_gains = defaultdict(list), defaultdict(list), defaultdict(list)
    counts = Counter()
    games, cap_games, eligible_cap_games = set(), set(), set()
    verdicts, veto_counts, casts_by_level, below_by_level, forced_by_level, random_by_level = (
        Counter() for _ in range(6)
    )
    passing_shortlist, omitted_budget = Counter(), Counter()
    level_options, kind_options, p_outside_top, random_surplus_loss = [], [], [], []
    random_kind_level_switches = 0
    late_blocks = []

    by_game_side = defaultdict(list)
    for row in rows:
        if row["schemaVersion"] != 1:
            raise ValueError(f"Unsupported trace schema: {row['schemaVersion']}")
        d = row["decision"]
        game = row["game"]
        by_game_side[(game, d["side"])].append(d)
        games.add(game)
        counts["decisions"] += 1
        reason = d["decisionReason"]
        verdicts[reason] += 1
        if "waitRoll" in d:
            counts["wait_rolls"] += 1

        if d["credits"] >= d["cap"] and d["cap"] > 0:
            counts["at_cap"] += 1
            cap_games.add(game)
            if reason != "NotEligible":
                eligible_cap_games.add(game)
                counts["eligible_cap"] += 1
                if "chosenAction" not in d:
                    counts["no_cast_at_cap"] += 1
        elif d["cap"] > 0 and d["cap"] - d["credits"] <= near_cap:
            counts["near_cap"] += 1

        chosen = chosen_candidate(d)
        if chosen is not None:
            key = (chosen["kind"], chosen["level"])
            credits[key].append(d["credits"])
            casts_by_level[key] += 1
            if reason == "ForcedAtCap":
                counts["forced_casts"] += 1
                forced_by_level[key] += 1
            else:
                below_by_level[key] += 1
            if reason == "RandomCast":
                random_by_level[key] += 1
            if "gain" in chosen:
                cast_gains[key].append(chosen["gain"])
            if chosen["kind"] == "Block" and d["emptyPlayable"] <= late_empty:
                late_blocks.append((game, d, chosen, row["boardId"]))

        passing_keep_move = False
        for candidate in d["candidates"]:
            if "gain" in candidate:
                verified[candidate["kind"], candidate["level"]].append(candidate["gain"])
            if candidate["keepsMove"] and candidate.get("vetoReason") in (None, "OverBudget"):
                passing_keep_move = True
        if passing_keep_move:
            counts["passing_keep_move"] += 1
            if chosen is None:
                counts["no_cast"] += 1
            elif not chosen["keepsMove"]:
                counts["ending_cast"] += 1

        if d["credits"] < d["cap"] and reason != "NotEligible":
            veto_counts.update(c.get("vetoReason", "Passed") for c in d["candidates"])
            gated = {(c["kind"], c["level"]) for c in d["candidates"] if c.get("inGateShortlist") and "vetoReason" not in c}
            omitted = {(c["kind"], c["level"]) for c in d["candidates"] if c.get("vetoReason") == "OverBudget"}
            counts["no_pass_but_omitted"] += bool(omitted and not gated)
            counts["extra_levels_omitted"] += bool(omitted - gated)
            for key in gated:
                passing_shortlist[key] += 1
            for key in omitted:
                omitted_budget[key] += 1

            pool = [c for c in d["candidates"] if c.get("selectionProbability", 0.0) > 0]
            if pool:
                kind_options.append(len({c["kind"] for c in pool}))
                level_options.append(len({(c["kind"], c["level"]) for c in pool}))
                weights = Counter()
                for c in pool:
                    weights[(c["kind"], c["level"])] += c["selectionProbability"]
                p_outside_top.append(1.0 - max(weights.values()))
                if reason == "RandomCast" and chosen is not None:
                    best_cand = max(pool, key=lambda c: c["surplus"])
                    loss = max(0.0, best_cand["surplus"] - chosen["surplus"])
                    random_surplus_loss.append(loss)
                    if (best_cand["kind"], best_cand["level"]) != (chosen["kind"], chosen["level"]) and loss > 1e-4:
                        random_kind_level_switches += 1

    waited_next = Counter()
    for (game, side), decs in by_game_side.items():
        decs.sort(key=lambda x: x["actionCount"])
        for idx, d in enumerate(decs):
            if d["decisionReason"] != "Waited":
                continue
            nxt = next((x for x in decs[idx + 1:] if "chosenAction" in x), None)
            if nxt is None:
                waited_next["NoLaterCast"] += 1
            elif nxt["decisionReason"] == "ForcedAtCap":
                waited_next["ForcedAtCap"] += 1
            else:
                waited_next["LaterCastBelowCap"] += 1

    print(f"Games traced: {len(games)}; decisions: {counts['decisions']}; games reaching cap: {len(cap_games)} (eligible: {len(eligible_cap_games)})")
    print(f"At cap: {counts['at_cap']} decisions ({counts['forced_casts']} forced casts, "
          f"{counts['no_cast_at_cap']} eligible decisions without a cast); within {near_cap} below cap: {counts['near_cap']}")
    print(f"Verdicts: {dict(verdicts)}; wait rolls: {counts['wait_rolls']}")
    if waited_next:
        print(f"Waited follow-ups: {dict(waited_next)}")
    print(f"Passing keep-move available: {counts['passing_keep_move']}; chose turn-ending cast: {counts['ending_cast']}; "
          f"chose no cast: {counts['no_cast']}")
    print(f"Casts by level ({sum(casts_by_level.values())}): {ordered_counts(casts_by_level)}")
    print(f"Below-cap casts ({sum(below_by_level.values())}): {ordered_counts(below_by_level)}")
    if forced_by_level:
        print(f"Forced-at-cap casts ({sum(forced_by_level.values())}): {ordered_counts(forced_by_level)}")
    if veto_counts:
        print(f"Below-cap candidate vetoes: {dict(veto_counts)}")
        if counts["extra_levels_omitted"] or counts["no_pass_but_omitted"]:
            print(f"Shortlist budget omissions: {counts['extra_levels_omitted']} had extra passing levels outside shortlist; "
                  f"{counts['no_pass_but_omitted']} had no passing shortlist cast")
    if level_options:
        print(f"Softmax pools: {len(level_options)} total; >1 level={sum(k > 1 for k in level_options)}; "
              f">1 kind={sum(k > 1 for k in kind_options)}; mean p_outside_top_level={mean(p_outside_top):.4f}")
    if random_surplus_loss:
        non_argmax = sum(x > 1e-4 for x in random_surplus_loss)
        print(f"RandomCast vs argmax: {non_argmax}/{len(random_surplus_loss)} non-argmax "
              f"({random_kind_level_switches} switched kind/level); mean_surplus_loss={mean(random_surplus_loss):.3f}; "
              f"max={max(random_surplus_loss):.3f}")

    print("\nPer-ability credits and chip gains:")
    for key in sorted(verified.keys() | credits.keys()):
        print(f"  {key[0]} {key[1]}: verified gain {distribution(verified[key]) if verified[key] else 'n=0'}")
        if credits[key]:
            gain_text = distribution(cast_gains[key]) if cast_gains[key] else "n=0"
            print(f"    cast credits {distribution(credits[key])}; cast gain {gain_text}")

    print(f"\nLate Block casts ({late_empty} or fewer empty cells): {len(late_blocks)}")
    for game, d, chosen, board_id in late_blocks:
        print(f"  game {game} ({board_id}), ply {d['actionCount']} {d['side']}: empty={d['emptyPlayable']} "
              f"credits={d['credits']} target={chosen['target']} gain={chosen.get('gain')} "
              f"plainScore={d.get('baselinePlainScore')} plainMove={d.get('bestPlainMove')}")
        print("\n".join("    " + row for row in board_rows(d)))


def summarize_games(games, trace_rows=None):
    games = sorted(games, key=lambda g: g["game"])
    wins_by_color = Counter()
    wins_by_spec = Counter()
    casts = Counter()
    est_gains, net_gains, forced_gains = [], [], []
    credits_lost = Counter()
    ability_ms_per_turn = []

    by_action = None
    if trace_rows is not None:
        by_action = {(r["game"], r["decision"]["actionCount"], r["decision"]["side"]): r["decision"] for r in trace_rows}

    for g in games:
        w = g["winner"]
        wins_by_color["Red" if w == 1 else "Blue" if w == -1 else "Draw"] += 1
        if w == 1:
            wins_by_spec[g["red"]] += 1
        elif w == -1:
            wins_by_spec[g["blue"]] += 1
        else:
            wins_by_spec["Draw"] += 1

        for side_key, spec_key in (("redIncome", "red"), ("blueIncome", "blue")):
            inc = g[side_key]
            credits_lost[g[spec_key]] += inc.get("creditsLostToCap") or 0
            turns = inc.get("ownTurns") or 0
            if turns > 0:
                ability_ms_per_turn.append(inc.get("abilityDecideMs", 0.0) / turns)

        for c in g["casts"]:
            casts[(c["kind"], c["level"])] += 1
            if c.get("estimatedGainChips") is not None:
                est_gains.append(c["estimatedGainChips"])
            if c.get("netGainChips") is not None:
                net_gains.append(c["netGainChips"])
                if by_action is not None:
                    d = by_action.get((g["game"], c["ply"], c["side"]))
                    if d and d["decisionReason"] == "ForcedAtCap":
                        forced_gains.append(c["netGainChips"])

    ability_ms_per_turn.sort()
    unfinished = sum(not g["terminal"] for g in games)
    print(f"Games: {len(games)} across {len({g['boardId'] for g in games})} boards; unfinished={unfinished}; "
          f"mean_plies={mean(g['plies'] for g in games):.2f}")
    print(f"Outcomes by color: {dict(wins_by_color)}; by spec: {dict(wins_by_spec)}")
    print(f"Casts: {sum(casts.values())} ({sum(casts.values())/(2*len(games)):.2f}/side) in {sum(bool(g['casts']) for g in games)}/{len(games)} games")
    if est_gains:
        print(f"Est gain chips: mean={mean(est_gains):.2f}, median={median(est_gains):.2f}, min={min(est_gains):.2f}, neg={sum(x < 0 for x in est_gains)}")
        print(f"Net surplus chips: mean={mean(net_gains):.2f}, median={median(net_gains):.2f}, min={min(net_gains):.2f}, neg={sum(x < 0 for x in net_gains)}")
    if forced_gains:
        print(f"Forced-at-cap surplus: mean={mean(forced_gains):.2f}, median={median(forced_gains):.2f}, min={min(forced_gains):.2f}, neg={sum(x < 0 for x in forced_gains)}")
    print(f"Credits lost to cap by spec: {dict(credits_lost)}")
    if ability_ms_per_turn:
        print(f"AbilityDecide ms/own-turn: mean={mean(ability_ms_per_turn):.1f}, p50={percentile(ability_ms_per_turn, 0.50):.1f}, "
              f"p95={percentile(ability_ms_per_turn, 0.95):.1f}, max={ability_ms_per_turn[-1]:.1f}")
    return games


def compare_matched_games(games_a, games_b, label_a, label_b):
    a_by_id = {g["game"]: g for g in games_a}
    b_by_id = {g["game"]: g for g in games_b}
    shared = sorted(a_by_id.keys() & b_by_id.keys())
    flips = sum(a_by_id[i]["winner"] != b_by_id[i]["winner"] for i in shared)
    print(f"\nMatched comparison ({label_a} vs {label_b}, n={len(shared)}): {flips} winner changes")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace", nargs="?", help="ability decision JSONL from economy-sim --trace-out")
    parser.add_argument("--games", help="optional game records JSONL from economy-sim --out")
    parser.add_argument("--compare-games", help="optional second game records JSONL to diff matched winners")
    parser.add_argument("--near-cap", type=int, default=25, help="credit window below the cap")
    parser.add_argument("--late-empty", type=int, default=12, help="maximum empty cells for a late Block cast")
    args = parser.parse_args()

    if not args.trace and not args.games:
        parser.error("Provide a trace path and/or --games path.")

    trace_rows = load_jsonl(args.trace) if args.trace else None
    if args.games:
        games = load_jsonl(args.games)
        summarize_games(games, trace_rows)
        if args.compare_games:
            other = load_jsonl(args.compare_games)
            compare_matched_games(games, other, Path(args.games).stem, Path(args.compare_games).stem)
        if trace_rows:
            print()
    if trace_rows:
        summarize_trace(trace_rows, args.near_cap, args.late_empty)


if __name__ == "__main__":
    main()
