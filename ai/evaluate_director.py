"""
Objective evaluation of the AI camera director against baselines.

Put this file in the same folder as director_server.py and the session_*.csv files, then run:

    py evaluate_director.py session_1.csv session_2.csv ... session_7.csv

What it does
  * Leave-one-session-out cross-validation: the model is trained on all sessions except one and tested on the
    session it has never seen (7 sessions -> 7 tests). Neighbouring rows are almost identical, so a random
    row split would look far better than it really is.
  * Every policy is replayed through the same safety rules as Unity (2 s minimum shot, never switch to a
    camera that cannot see the subject), so the comparison is fair.
  * Policies compared:
      random            random camera that can see the subject
      majority          always the most common human camera in the training sessions
      fixed default     always PLAYER_STABILIZED (what a viewer gets without a director)
      rule policy       the FirstHand event rules in director_server.py
      event lookup      the most common human camera per event (learned table, no ML)
      model             Random Forest, best camera (with the 2 s hold)
      model + stable    same, but only switches when the new camera is clearly better (hysteresis)
      model deployed    the real director_server.model_choice (includes its variety rule)
  * Metrics: agreement with the human operator, macro-F1, switches per minute, average shot length,
    and % of time the chosen camera can see the subject.

Two label modes (both are run unless you pass --only):
  native   labels exactly as recorded (up to 13 camera names; older sessions used cameras that no longer exist)
  five     old camera names are mapped onto the five current cameras (see MAP5 below). Use this for the report,
           because it matches the system you actually built.

Outputs: director_eval_results.csv, director_eval_report.md (and director_eval.png if matplotlib is installed).
Add --save-model to also write director_model_5cam.pkl (trained on all sessions, five cameras).
"""
import argparse
import csv
import os
import pickle
import random
import sys

import numpy as np
import pandas as pd
from sklearn.ensemble import RandomForestClassifier
from sklearn.metrics import f1_score

HERE = os.path.dirname(os.path.abspath(__file__))
MIN_SHOT = 2.0
FIVE = ["PLAYER_STABILIZED", "TORSO_ANCHORED", "OTS_HAND", "OTS_CLOSE", "CLOSE_BOTH_HANDS"]

# Old camera names -> the five cameras in the current system (the same idea as VRAIDirectorLink:
# Wide->TORSO_ANCHORED, Follow->PLAYER_STABILIZED, Orbit->CLOSE_BOTH_HANDS, CloseUp->OTS_HAND).
MAP5 = {
    "PLAYER_STABILIZED": "PLAYER_STABILIZED", "TORSO_ANCHORED": "TORSO_ANCHORED",
    "OTS_HAND": "OTS_HAND", "OTS_CLOSE": "OTS_CLOSE", "CLOSE_BOTH_HANDS": "CLOSE_BOTH_HANDS",
    "WIDE_FOLLOW": "TORSO_ANCHORED", "WIDE_SCENE_FIXED": "TORSO_ANCHORED",
    "DYNAMIC_TRACKING": "PLAYER_STABILIZED", "RAW_FPV": "PLAYER_STABILIZED", "CROPPED_FPV": "PLAYER_STABILIZED",
    "ORBIT_TWO_HAND": "CLOSE_BOTH_HANDS", "POSE_HANDS": "CLOSE_BOTH_HANDS",
    "OTS_HAND_ALT": "OTS_HAND",
}
IGNORE = {"Time", "Frame", "FPS", "Mode", "ActiveCamera", "BestCamera", "Scene", "Player", "Event", "Label"}

sys.path.insert(0, HERE)
import director_server as ds  # noqa: E402  (the real policy code that runs in the game)


# ----------------------------------------------------------------------------- data
def load_sessions(paths, mode):
    sessions = []
    for p in paths:
        df = pd.read_csv(p)
        with open(p, newline="", encoding="utf-8") as fh:
            rows = list(csv.DictReader(fh))
        if "BestCamera" in df.columns and df["BestCamera"].notna().any():
            lab = df["BestCamera"]
        else:
            lab = df["ActiveCamera"].where(df["Mode"] == "MANUAL")
        if mode == "five":
            lab = lab.map(MAP5)
            drop = [k for k in rows[0] if k.startswith("Vis_") and k[4:] not in FIVE]
            df = df.drop(columns=[c for c in drop if c in df.columns])
            for r in rows:
                for k in drop:
                    r.pop(k, None)
        df["Label"] = lab
        sessions.append({"name": os.path.basename(p), "df": df, "rows": rows})
    return sessions


def feature_columns(train_df):
    cols = []
    for c in train_df.columns:
        if c in IGNORE or c.startswith("_"):
            continue
        s = pd.to_numeric(train_df[c], errors="coerce")
        if s.notna().mean() > 0.9:
            cols.append(c)
    return cols


def matrix(df, cols, events):
    X = df[cols].apply(pd.to_numeric, errors="coerce").fillna(0.0).values
    ev = df["Event"].fillna("").values if "Event" in df.columns else np.array([""] * len(df))
    E = np.array([[1.0 if e == v else 0.0 for v in events] for e in ev]).reshape(len(df), len(events))
    return np.hstack([X, E])


# ----------------------------------------------------------------------------- simulation
def simulate(rows, policy, min_shot=MIN_SHOT):
    """Replay a session through a policy with Unity's safety rules. Returns the chosen camera per row."""
    chosen, current, last = [], "", -1e9
    for i, r in enumerate(rows):
        t = float(r["Time"])
        wanted = policy(r, current, i)
        if not current:
            current, last = wanted, t
        elif wanted and wanted != current and t - last >= min_shot and ds.visible(r, wanted):
            current, last = wanted, t
        chosen.append(current)
    return chosen


def shot_stats(rows, chosen):
    times = [float(r["Time"]) for r in rows]
    sw = [i for i in range(1, len(chosen)) if chosen[i] != chosen[i - 1]]
    minutes = max((times[-1] - times[0]) / 60.0, 1e-6)
    cuts = [times[0]] + [times[i] for i in sw] + [times[-1]]
    shots = [b - a for a, b in zip(cuts[:-1], cuts[1:])]
    return len(sw), minutes, shots


class CachedClf:
    """Lets the REAL director_server.model_choice run on probabilities computed in one batch."""
    def __init__(self, P, classes):
        self.P, self.classes_, self.i = P, np.array(classes), 0

    def predict_proba(self, X):
        return [self.P[self.i]]


def make_policies(rows, P, classes, cols, events, train_labels, event_table, rng):
    idx = {c: k for k, c in enumerate(classes)}
    majority = train_labels.value_counts().index[0]
    cached = CachedClf(P, classes)
    m = {"clf": cached, "columns": cols, "events": events}

    def visible_cams(d):
        return [c for c in ds.cameras(d)]

    def random_pol(d, cur, i):
        cams = [c for c in visible_cams(d) if ds.visible(d, c)]
        return rng.choice(cams) if cams else cur

    def majority_pol(d, cur, i):
        return majority

    def fixed_pol(d, cur, i):
        return "PLAYER_STABILIZED"

    def rule_pol(d, cur, i):
        return ds.rule_choice(d, cur)

    def lookup_pol(d, cur, i):
        return event_table.get(d.get("Event", ""), majority)

    def best_visible(d, i):
        cams = [c for c in visible_cams(d) if c in idx and ds.visible(d, c)]
        if not cams:
            return None
        return max(cams, key=lambda c: P[i][idx[c]])

    def model_pol(d, cur, i):
        return best_visible(d, i) or cur

    def stable_pol(d, cur, i, margin=0.10):
        best = best_visible(d, i)
        if best is None:
            return cur
        if cur in idx and ds.visible(d, cur) and P[i][idx[best]] - P[i][idx[cur]] < margin:
            return cur
        return best

    def deployed_pol(d, cur, i):
        cached.i = i
        return ds.model_choice(d, m, cur)

    def reset():
        ds.CAMERA_HISTORY.clear()
        ds.LAST_EVENT = None

    return {
        "random": (random_pol, MIN_SHOT, None),
        "majority": (majority_pol, MIN_SHOT, None),
        "fixed default (PLAYER_STABILIZED)": (fixed_pol, MIN_SHOT, None),
        "rule policy": (rule_pol, MIN_SHOT, None),
        "event lookup": (lookup_pol, MIN_SHOT, None),
        "model (no hold)": (model_pol, 0.0, None),
        "model": (model_pol, MIN_SHOT, None),
        "model + stable": (stable_pol, MIN_SHOT, None),
        "model deployed (server code)": (deployed_pol, MIN_SHOT, reset),
    }


# ----------------------------------------------------------------------------- evaluation
def evaluate(sessions, n_trees, seed):
    names = [s["name"] for s in sessions]
    acc = {}  # policy -> list of per-session dicts
    pooled = {}  # policy -> lists for pooled metrics
    human = {"sw": 0, "min": 0.0, "shots": []}
    rng = random.Random(seed)

    for k, test in enumerate(sessions):
        train_df = pd.concat([s["df"] for j, s in enumerate(sessions) if j != k], ignore_index=True)
        train_df = train_df[train_df["Label"].notna()].reset_index(drop=True)
        cols = feature_columns(train_df)
        events = sorted(train_df["Event"].dropna().unique()) if "Event" in train_df.columns else []
        Xtr, ytr = matrix(train_df, cols, events), train_df["Label"]
        clf = RandomForestClassifier(n_estimators=n_trees, max_depth=8, class_weight="balanced",
                                     random_state=seed, n_jobs=-1)
        clf.fit(Xtr, ytr)
        classes = list(clf.classes_)
        tdf = test["df"]
        P = clf.predict_proba(matrix(tdf, cols, events))
        event_table = (pd.DataFrame({"e": train_df["Event"].values, "y": ytr.values})
                       .groupby("e")["y"].agg(lambda s: s.value_counts().index[0]).to_dict())
        labels = tdf["Label"].values
        labeled = np.array([isinstance(x, str) for x in labels])
        rows = test["rows"]

        # the human operator's own switching, as the reference for "watchable"
        hl = [x if isinstance(x, str) else "" for x in labels]
        hsw, hmin, hshots = shot_stats(rows, hl)
        human["sw"] += hsw
        human["min"] += hmin
        human["shots"] += hshots

        pols = make_policies(rows, P, classes, cols, events, ytr, event_table, rng)
        for name, (fn, hold, reset) in pols.items():
            if reset:
                reset()
            chosen = simulate(rows, fn, hold)
            ch = np.array(chosen)
            agree = float((ch[labeled] == labels[labeled]).mean())
            labs = sorted(set(labels[labeled]) | set(ch[labeled]))
            f1 = float(f1_score(labels[labeled], ch[labeled], labels=labs, average="macro", zero_division=0))
            vis = float(np.mean([ds.visible(r, c) for r, c in zip(rows, chosen)]))
            sw, minutes, shots = shot_stats(rows, chosen)
            acc.setdefault(name, []).append({"agree": agree, "f1": f1, "vis": vis})
            p = pooled.setdefault(name, {"sw": 0, "min": 0.0, "shots": [], "y": [], "c": []})
            p["sw"] += sw
            p["min"] += minutes
            p["shots"] += shots
            p["y"] += list(labels[labeled])
            p["c"] += list(ch[labeled])
        print("  fold %d/%d done (%s, %d rows)" % (k + 1, len(sessions), test["name"], len(rows)))

    table = []
    for name, per in acc.items():
        p = pooled[name]
        y, c = np.array(p["y"]), np.array(p["c"])
        labs = sorted(set(y) | set(c))
        table.append({
            "policy": name,
            "agreement_%": 100 * float(np.mean(y == c)),
            "agree_mean_over_sessions_%": 100 * float(np.mean([x["agree"] for x in per])),
            "agree_sd_%": 100 * float(np.std([x["agree"] for x in per])),
            "macro_F1": float(f1_score(y, c, labels=labs, average="macro", zero_division=0)),
            "switches_per_min": p["sw"] / max(p["min"], 1e-6),
            "avg_shot_s": float(np.mean(p["shots"])) if p["shots"] else float("nan"),
            "sees_subject_flag_%": 100 * float(np.mean([x["vis"] for x in per])),
        })
    ref = {
        "policy": "human operator (reference)", "agreement_%": 100.0, "agree_mean_over_sessions_%": 100.0,
        "agree_sd_%": 0.0, "macro_F1": 1.0, "switches_per_min": human["sw"] / max(human["min"], 1e-6),
        "avg_shot_s": float(np.mean(human["shots"])), "sees_subject_flag_%": float("nan"),
    }
    return pd.DataFrame([ref] + table), names


def save_model(sessions, path, n_trees, seed):
    df = pd.concat([s["df"] for s in sessions], ignore_index=True)
    df = df[df["Label"].notna()].reset_index(drop=True)
    cols = feature_columns(df)
    events = sorted(df["Event"].dropna().unique())
    clf = RandomForestClassifier(n_estimators=n_trees, max_depth=8, class_weight="balanced",
                                 random_state=seed, n_jobs=-1)
    clf.fit(matrix(df, cols, events), df["Label"])
    with open(path, "wb") as fh:
        pickle.dump({"clf": clf, "columns": cols, "events": events}, fh)
    print("Saved %s (classes: %s)" % (path, ", ".join(clf.classes_)))


def fmt(df):
    out = df.copy()
    for c in out.columns[1:]:
        out[c] = out[c].map(lambda v: "-" if pd.isna(v) else "%.2f" % v)
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("sessions", nargs="+")
    ap.add_argument("--only", choices=["native", "five"], help="run just one label mode")
    ap.add_argument("--trees", type=int, default=200)
    ap.add_argument("--seed", type=int, default=0)
    ap.add_argument("--save-model", action="store_true", help="write director_model_5cam.pkl")
    a = ap.parse_args()
    if len(a.sessions) < 3:
        sys.exit("Need at least 3 session files for leave-one-session-out testing.")

    md, all_tables = [], {}
    for mode in (["native", "five"] if not a.only else [a.only]):
        print("\n=== label mode: %s ===" % mode)
        sessions = load_sessions(a.sessions, mode)
        n_rows = sum(int(s["df"]["Label"].notna().sum()) for s in sessions)
        df, _ = evaluate(sessions, a.trees, a.seed)
        all_tables[mode] = df
        print("\n" + fmt(df).to_string(index=False))
        md.append("## Label mode: %s\n\n%d labelled rows, %d sessions, leave-one-session-out.\n\n%s\n"
                  % (mode, n_rows, len(sessions), fmt(df).to_markdown(index=False)))
        df.insert(0, "label_mode", mode)
        if mode == "five" and a.save_model:
            save_model(sessions, "director_model_5cam.pkl", a.trees, a.seed)

    pd.concat(all_tables.values()).to_csv("director_eval_results.csv", index=False)
    with open("director_eval_report.md", "w", encoding="utf-8") as fh:
        fh.write("# AI director evaluation\n\n" + "\n".join(md))
    print("\nWrote director_eval_results.csv and director_eval_report.md")

    try:
        import matplotlib
        matplotlib.use("Agg")
        import matplotlib.pyplot as plt
        mode = "five" if "five" in all_tables else list(all_tables)[0]
        t = all_tables[mode]
        t = t[t["policy"] != "human operator (reference)"]
        fig, ax = plt.subplots(1, 2, figsize=(12, 4.5))
        ax[0].barh(t["policy"], t["agreement_%"], color="#3b6ea5")
        ax[0].set_xlabel("agreement with human operator (%)")
        ax[0].invert_yaxis()
        ax[1].barh(t["policy"], t["switches_per_min"], color="#b5651d")
        ax[1].set_xlabel("camera switches per minute")
        ax[1].invert_yaxis()
        ax[1].set_yticklabels([])
        fig.suptitle("Camera selection vs baselines (%s labels, leave-one-session-out)" % mode)
        fig.tight_layout()
        fig.savefig("director_eval.png", dpi=150)
        print("Wrote director_eval.png")
    except Exception as e:  # chart is optional
        print("(No chart:", e, ")")


if __name__ == "__main__":
    main()
