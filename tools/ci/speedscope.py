"""把 dotnet-trace 的 speedscope 檔整理成「畫面執行緒上，每個 IslandBar 方法佔多少時間」"""
import collections
import json
import re
import sys

d = json.load(open(sys.argv[1], encoding="utf-8"))
frames = [f["name"] for f in d["shared"]["frames"]]


def short(n):
    n = re.sub(r"\(.*$", "", n)
    n = n.replace("IslandBar!", "").replace("IslandBar.", "")
    return n


rows = []
for prof in d["profiles"]:
    incl = collections.Counter()      # 含往下呼叫
    own = collections.Counter()       # 停在這個 IslandBar 方法（或它呼叫的系統函式）
    leaf = collections.Counter()
    stack, last, total = [], None, 0.0
    busy = 0.0
    for ev in prof["events"]:
        at = ev["at"]
        if last is not None and stack and at > last:
            dt = at - last
            total += dt
            names = [frames[i] for i in stack]
            mine = [short(n) for n in names if n.startswith("IslandBar!IslandBar")]
            top = names[-1]
            real = [n for n in names if n not in ("CPU_TIME", "UNMANAGED_CODE_TIME")]
            idle = any(k in (real[-1] if real else "") for k in ("GetMessage", "WaitMessage", "WaitForMultipleObjects", "Sleep", "Wait", "PortableThreadPool", "LowLevelLifoSemaphore"))
            if not idle:
                busy += dt
            for n in set(mine):
                incl[n] += dt
            if mine:
                own[mine[-1]] += dt
                if real:
                    leaf[mine[-1] + "  ←  " + short(real[-1])] += dt
        last = at
        if ev["type"] == "O":
            stack.append(ev["frame"])
        elif stack:
            stack.pop()
    rows.append((busy, total, prof.get("name", ""), incl, own, leaf))

rows.sort(key=lambda r: -r[0])
unit = d["profiles"][0].get("unit", "")
for busy, total, name, incl, own, leaf in rows[:7]:
    print(f"-- {name}：取樣 {total:.0f} {unit}，不在等待 {busy:.0f}")
    for title, c in (("含往下", incl), ("自己", own), ("最底層", leaf)):
        items = [f"{n} {v:.0f}" for n, v in c.most_common(26 if title != "最底層" else 22) if v > total * 0.0004]
        if items:
            print(f"   [{title}] " + " | ".join(items))
