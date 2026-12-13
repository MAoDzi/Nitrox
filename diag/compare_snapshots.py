#!/usr/bin/env python3
"""Compare Nitrox world snapshots (coop-build diagnostics).

The server command `snapshot` writes snapshot-<id>-server.tsv and asks every client to write
snapshot-<id>-client-<player>-<pid>.tsv. This script lines them up and reports where the views diverge.

Usage:
  compare_snapshots.py                      # latest snapshot in the default Nitrox logs folder
  compare_snapshots.py --id 20261213-021500 # a given snapshot
  compare_snapshots.py --dir <folder>       # another logs folder (e.g. files received from a friend)
  compare_snapshots.py file1.tsv file2.tsv  # explicit files (one server file + client files)
"""
import argparse
import glob
import math
import os
import re
import sys

PLAYER_POSITION_TOLERANCE = 5.0   # metres; snapshots are not taken at the exact same instant
ENTITY_POSITION_TOLERANCE = 2.0   # metres
NEARBY_RADIUS = 20.0              # metres around a player where the client should know the server's entities
FOLLOW_LAG_TOLERANCE = 8.0        # metres a copy following its owner may trail behind a swimming creature
TOP = 15


def default_logs_dir():
    if sys.platform == "darwin":
        return os.path.expanduser("~/Library/Application Support/Nitrox/logs")
    if os.name == "nt":
        return os.path.join(os.environ.get("APPDATA", ""), "Nitrox", "logs")
    return os.path.expanduser("~/.config/Nitrox/logs")


def parse_extra(text):
    return dict(part.split("=", 1) for part in text.split() if "=" in part)


def to_pos(row):
    try:
        return float(row["x"]), float(row["y"]), float(row["z"])
    except (ValueError, KeyError):
        return None


def distance(a, b):
    return math.sqrt(sum((x - y) ** 2 for x, y in zip(a, b)))


def fmt_pos(p):
    return "-" if p is None else f"({p[0]:.1f}, {p[1]:.1f}, {p[2]:.1f})"


class Snapshot:
    def __init__(self, path):
        self.path = path
        self.header = {}
        self.rows = []
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.rstrip("\n")
                if not line:
                    continue
                if line.startswith("#"):
                    parts = line[1:].strip().split("\t")
                    if parts and parts[0] == "snapshot":
                        self.header["id"] = parts[1] if len(parts) > 1 else "?"
                        for part in parts[2:]:
                            if "=" in part:
                                key, value = part.split("=", 1)
                                self.header[key] = value
                    continue
                cols = line.split("\t")
                if cols[0] == "kind":
                    continue
                cols += [""] * (9 - len(cols))
                row = dict(zip(["kind", "id", "name", "tech", "parent", "x", "y", "z", "extra"], cols[:9]))
                row["pos"] = to_pos(row)
                row["extra"] = parse_extra(row["extra"])
                self.rows.append(row)
        self.side = self.header.get("side", "?")
        self.player = self.header.get("player", "server")

    def of_kind(self, kind):
        return [r for r in self.rows if r["kind"] == kind]

    def entities(self):
        return {r["id"]: r for r in self.of_kind("entity") if r["id"] != "-"}


def find_files(args):
    if args.files:
        return args.files
    folder = args.dir or default_logs_dir()
    server_files = sorted(glob.glob(os.path.join(folder, "snapshot-*-server.tsv")))
    if not server_files:
        sys.exit(f"No server snapshot in {folder}. Type /snapshot in the game chat (as admin) first.")
    if args.id:
        snapshot_id = args.id
    else:
        snapshot_id = re.match(r"snapshot-(.+)-server\.tsv", os.path.basename(server_files[-1])).group(1)
    files = glob.glob(os.path.join(folder, f"snapshot-{snapshot_id}-*.tsv"))
    if not files:
        sys.exit(f"No files for snapshot {snapshot_id} in {folder}")
    return files


def section(title):
    print()
    print("=" * len(title))
    print(title)
    print("=" * len(title))


def is_follow_lag(gap, owner, copies):
    """A copy that follows the owner's updates trails a moving creature by a few metres: not a sync bug."""
    if gap > FOLLOW_LAG_TOLERANCE or owner not in copies:
        return False
    return all(row["extra"].get("rc") == "True" for player, row in copies.items() if player != owner)


def report_control(clients, server_locks, server_entities):
    """Who moves each creature: the owner per the server, whether the owner's copy runs, whether the others follow it.

    Uses the per-entity state written by recent clients (rc, watched, lock, self); older snapshots lack it and are skipped.
    """
    by_player = {c.player: c.entities() for c in clients}
    if not any("rc" in r["extra"] for entities in by_player.values() for r in entities.values()):
        return 0
    section("Qui fait bouger les créatures")
    issues = 0
    paused_owner, free_copies, silent_owner, no_owner_divergent = [], [], [], []
    for entity_id in set().union(*[set(e) for e in by_player.values()]):
        copies = {p: e[entity_id] for p, e in by_player.items() if entity_id in e and e[entity_id]["extra"].get("destroyed") != "True"}
        if not copies or not any(r["extra"].get("swim") == "True" for r in copies.values()):
            continue
        owner = server_locks.get(entity_id)
        name = next(iter(copies.values()))["name"]
        if owner in copies:
            own = copies[owner]["extra"]
            if own.get("active") == "False":
                paused_owner.append((entity_id, name, owner, own))
            if own.get("watched") != "True":
                silent_owner.append((entity_id, name, owner))
            for player, row in copies.items():
                if player != owner and row["extra"].get("active") == "True" and row["extra"].get("rc") != "True":
                    free_copies.append((entity_id, name, owner, player))
        elif owner is None:
            positions = [r["pos"] for r in copies.values() if r["pos"] and r["extra"].get("active") == "True"]
            if len(positions) >= 2 and max(distance(a, b) for a in positions for b in positions) > ENTITY_POSITION_TOLERANCE:
                no_owner_divergent.append((entity_id, name))
    if paused_owner:
        issues += 1
        print(f"!! {len(paused_owner)} créatures dont le contrôleur a sa copie en pause (elle ne bouge plus chez lui, il n'envoie plus rien)")
        for entity_id, name, owner, extra in paused_owner[:TOP]:
            print(f"     {entity_id}  {name}  contrôleur {owner}  self={extra.get('self')} parent={extra.get('parent')} parent_active={extra.get('parent_active')} niveau={extra.get('level')}")
    if silent_owner:
        issues += 1
        print(f"!! {len(silent_owner)} créatures dont le contrôleur n'envoie pas la position (verrou sans diffusion)")
        for entity_id, name, owner in silent_owner[:TOP]:
            print(f"     {entity_id}  {name}  contrôleur {owner}")
    if free_copies:
        issues += 1
        print(f"!! {len(free_copies)} copies qui nagent avec leur IA locale alors qu'un autre joueur les contrôle (pas encore 'gelées')")
        for entity_id, name, owner, player in free_copies[:TOP]:
            print(f"     {entity_id}  {name}  contrôleur {owner}, copie libre chez {player}")
    if no_owner_divergent:
        print(f"?? {len(no_owner_divergent)} créatures sans contrôleur qui divergent entre joueurs (chacun fait tourner sa propre IA)")
        for entity_id, name in no_owner_divergent[:TOP]:
            print(f"     {entity_id}  {name}")
    if not (paused_owner or silent_owner or free_copies or no_owner_divergent):
        print("ok chaque créature suivie par un seul joueur, les autres copies suivent")
    return issues


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("files", nargs="*")
    parser.add_argument("--dir")
    parser.add_argument("--id")
    args = parser.parse_args()

    snapshots = [Snapshot(path) for path in find_files(args)]
    servers = [s for s in snapshots if s.side == "server"]
    clients = [s for s in snapshots if s.side == "client"]
    if len(servers) != 1:
        sys.exit(f"Expected exactly one server snapshot, found {len(servers)}")
    server = servers[0]
    server_entities = server.entities()
    server_players = {r["name"]: r for r in server.of_kind("player")}
    server_locks = {r["id"]: r["name"] for r in server.of_kind("lock")}
    player_ids = {r["id"] for s in snapshots for r in s.rows if r["kind"] in ("player", "self")}

    section(f"Snapshot {server.header.get('id', '?')}")
    print(f"Serveur : {len(server_entities)} objets, {len(server_players)} joueurs connus, {len(server_locks)} verrous")
    for client in clients:
        print(f"Joueur {client.player} : {len(client.entities())} objets, {len(client.of_kind('player'))} autres joueurs vus, "
              f"{len(client.of_kind('lock'))} verrous  ({os.path.basename(client.path)})")
    connected = [name for name, row in server_players.items() if row["extra"].get("connected") == "True"]
    missing_clients = [name for name in connected if name not in {c.player for c in clients}]
    if missing_clients:
        print(f"!! Pas de snapshot reçu pour : {', '.join(missing_clients)} (fichiers pas encore copiés ici ?)")

    issues = 0

    section("Joueurs")
    self_positions = {}
    for client in clients:
        for row in client.of_kind("self"):
            self_positions[client.player] = row["pos"]
            server_row = server_players.get(client.player)
            if server_row and row["pos"] and server_row["pos"]:
                gap = distance(row["pos"], server_row["pos"])
                if gap > PLAYER_POSITION_TOLERANCE:
                    issues += 1
                    print(f"!! {client.player} : position chez lui {fmt_pos(row['pos'])}, sur le serveur {fmt_pos(server_row['pos'])} -> {gap:.1f} m d'écart")
    for client in clients:
        seen = {r["name"]: r for r in client.of_kind("player")}
        for name in connected:
            if name != client.player and name not in seen:
                issues += 1
                print(f"!! {client.player} ne voit pas du tout {name} (pas de joueur distant créé)")
        for name, row in seen.items():
            extra = row["extra"]
            problems = []
            if extra.get("body_active") == "False" or extra.get("model_active") == "False":
                problems.append(f"modèle inactif (body_active={extra.get('body_active')}, model_active={extra.get('model_active')})")
            renderers = extra.get("renderers", "")
            if renderers.startswith("0/"):
                problems.append(f"aucun rendu visible ({renderers})")
            if extra.get("collider") == "False":
                problems.append("collision désactivée")
            reference = self_positions.get(name) or (server_players.get(name) or {}).get("pos")
            if reference and row["pos"]:
                gap = distance(reference, row["pos"])
                if gap > PLAYER_POSITION_TOLERANCE:
                    problems.append(f"vu à {fmt_pos(row['pos'])} au lieu de {fmt_pos(reference)} ({gap:.1f} m)")
            if name not in server_players:
                problems.append("inconnu du serveur")
            if problems:
                issues += 1
                print(f"!! {client.player} voit {name} : " + " ; ".join(problems))
            else:
                print(f"ok {client.player} voit {name} correctement ({renderers} rendus visibles)")

    for client in clients:
        section(f"Objets chez {client.player}")
        entities = client.entities()
        destroyed = [r for r in entities.values() if r["extra"].get("destroyed") == "True"]
        if destroyed:
            issues += 1
            print(f"!! {len(destroyed)} objets encore enregistrés mais détruits côté jeu (fuite ou suppression ratée)")
            for r in destroyed[:TOP]:
                print(f"     {r['id']}  serveur: {server_entities.get(r['id'], {}).get('name', 'inconnu')}")

        ghosts = [r for i, r in entities.items() if i not in server_entities and i not in player_ids and r["extra"].get("destroyed") != "True"]
        if ghosts:
            issues += 1
            print(f"!! {len(ghosts)} objets que le serveur ne connaît pas (fantômes ou jamais envoyés)")
            for r in ghosts[:TOP]:
                print(f"     {r['id']}  {r['name']} [{r['tech']}] {fmt_pos(r['pos'])}")

        moved = []
        tech_mismatch = []
        for entity_id, r in entities.items():
            s = server_entities.get(entity_id)
            if not s:
                continue
            if r["pos"] and s["pos"]:
                gap = distance(r["pos"], s["pos"])
                if gap > ENTITY_POSITION_TOLERANCE:
                    moved.append((gap, r, s))
            if s["tech"] not in ("-", "None") and r["tech"] not in ("-", "None") and s["tech"] != r["tech"]:
                tech_mismatch.append((r, s))
        if moved:
            issues += 1
            moved.sort(key=lambda item: -item[0])
            print(f"!! {len(moved)} objets à une autre position que sur le serveur (> {ENTITY_POSITION_TOLERANCE} m)")
            for gap, r, s in moved[:TOP]:
                print(f"     {r['id']}  {r['name']} [{r['tech']}]  ici {fmt_pos(r['pos'])}  serveur {fmt_pos(s['pos'])}  ({gap:.1f} m)")
        if tech_mismatch:
            issues += 1
            print(f"!! {len(tech_mismatch)} objets dont le type diffère du serveur")
            for r, s in tech_mismatch[:TOP]:
                print(f"     {r['id']}  ici {r['tech']}  serveur {s['tech']}")

        me = self_positions.get(client.player)
        if me:
            nearby_missing = [s for i, s in server_entities.items()
                              if s["pos"] and i not in entities and s["name"] not in ("GlobalRootEntity", "PlayerEntity")
                              and distance(s["pos"], me) <= NEARBY_RADIUS]
            if nearby_missing:
                print(f"?? {len(nearby_missing)} objets du serveur à moins de {NEARBY_RADIUS:.0f} m de {client.player} absents chez lui "
                      f"(normal s'ils sont dans un inventaire ou pas encore chargés)")
                for s in nearby_missing[:TOP]:
                    print(f"     {s['id']}  {s['name']} [{s['tech']}] {fmt_pos(s['pos'])}")

        client_locks = {r["id"]: r["extra"].get("lock") for r in client.of_kind("lock")}
        wrong = [(i, server_locks.get(i)) for i in client_locks if server_locks.get(i) != client.player]
        unknown = [i for i, owner in server_locks.items() if owner == client.player and i not in client_locks]
        if wrong:
            issues += 1
            print(f"!! {len(wrong)} verrous que {client.player} croit avoir mais que le serveur attribue ailleurs")
            for i, owner in wrong[:TOP]:
                print(f"     {i}  serveur: {owner or 'personne'}  ({entities.get(i, {}).get('name', '?')})")
        if unknown:
            issues += 1
            print(f"!! {len(unknown)} verrous que le serveur donne à {client.player} sans qu'il le sache")
            for i in unknown[:TOP]:
                print(f"     {i}  ({server_entities.get(i, {}).get('name', '?')})")
        if not (destroyed or ghosts or moved or tech_mismatch or wrong or unknown):
            print("ok rien d'anormal")

    if len(clients) >= 2:
        section("Entre joueurs")
        for index, a in enumerate(clients):
            for b in clients[index + 1:]:
                ea, eb = a.entities(), b.entities()
                diverging = []
                lagging = 0
                for entity_id in ea.keys() & eb.keys():
                    pa, pb = ea[entity_id]["pos"], eb[entity_id]["pos"]
                    if pa and pb and distance(pa, pb) > ENTITY_POSITION_TOLERANCE:
                        if is_follow_lag(distance(pa, pb), server_locks.get(entity_id), {a.player: ea[entity_id], b.player: eb[entity_id]}):
                            lagging += 1
                            continue
                        diverging.append((distance(pa, pb), entity_id, ea[entity_id], eb[entity_id]))
                if lagging:
                    print(f"ok {lagging} créatures suivies avec un léger retard (< {FOLLOW_LAG_TOLERANCE:.0f} m, normal pendant qu'elles nagent)")
                if diverging:
                    issues += 1
                    diverging.sort(key=lambda item: -item[0])
                    print(f"!! {len(diverging)} objets à des positions différentes chez {a.player} et {b.player}")
                    for gap, entity_id, ra, rb in diverging[:TOP]:
                        print(f"     {entity_id}  {ra['name']}  {a.player} {fmt_pos(ra['pos'])}  {b.player} {fmt_pos(rb['pos'])}  ({gap:.1f} m)")
                else:
                    print(f"ok {a.player} et {b.player} voient les objets communs au même endroit")

        issues += report_control(clients, server_locks, server_entities)

    section("Bilan")
    print("Aucune divergence repérée." if issues == 0 else f"{issues} type(s) de divergence à examiner (lignes '!!').")


if __name__ == "__main__":
    main()
