"""The Major trophies of the game, for the item list: every item called "Champion / Finalist / Semifinalist /
Quarterfinalist at ..." that has a model to show.

The trophies of the CS2 Majors (2024 on) print their text while the game runs (panorama/layout/composite/
trophy_cs2_champions.vxml and _finalists.vxml): the event's short name, the teams by their place (pro_event_results) and,
on the champions' trophy, their five players (pro_players, by the team they played for at the event). The game files only
hold the players' nicknames; their real names come from the descriptions of their autograph stickers. The older trophies
have their text in their textures, and those from 2015 to 2023 are one model for all events."""

import re

PLACES = ("Champion", "Finalist", "Semifinalist", "Quarterfinalist")
KEY = "trophy:"             # an item's key in the lists: "trophy:5419"
DIVIDER = " • "
_NAME = re.compile(r"^(%s) at (.+)$" % "|".join(PLACES))
_SIGNED = re.compile(r"^stickerkit_desc_\w+?_signature_([a-z0-9_\-]+?)(?:_foil|_gold|_holo|_glitter|_embroidered|_champion)*$")
_WHO = re.compile(r"sticker was autographed by professional player (.+?) playing for", re.I)
# The one name the autograph texts (and the trophy in the game) have the wrong way round: "Golubenko Danil".
NAMES = {"molodoy": "Danil Golubenko"}
# The trophy in the game carries the players who really won. The item list has another one for Falcons in Cologne.
PLAYED = {("26", "kyxsan"): "karrigan"}


def key_of(did):
    return KEY + str(did)


def id_of(key):
    """The item number behind a key, or ""."""
    return key[len(KEY):] if key.startswith(KEY) else ""


def picture_of(model, event, place):
    """The file name of the add-on's own picture: one for each model, and for each event where the text differs."""
    name = model.rsplit("/", 1)[-1].rsplit(".", 1)[0]
    if name.startswith("trophy_cs2"):
        return "trophy_%s_%s" % (event, "champion" if place == PLACES[0] else "finalists")
    return name


def build(items, tokens, loc):
    """{item number: {"name", "place", "event", "label", "model", "icon", "lines": the printed text (none: it is in the
    textures), "about": who won it, for the search}}. items: the item list, tokens: the English texts by lower case key."""
    full = {}
    for k, text in tokens.items():
        m = _SIGNED.match(k) if "_signature_" in k else None
        who = _WHO.search(text) if m and isinstance(text, str) else None
        if who:
            full.setdefault(m.group(1), who.group(1).strip())
    out, events = {}, {}
    results, players = items.get("pro_event_results") or {}, items.get("pro_players") or {}

    def player(event, pl):
        nick = pl.get("name", "")
        code = (pl.get("code") or nick).lower()
        if (event, nick) in PLAYED:
            nick = PLAYED[(event, nick)]
            code = nick.lower()
        name = NAMES.get(nick.lower()) or full.get(code)
        if not name or " " not in name:
            return nick
        first, rest = name.split(" ", 1)
        return "%s '%s' %s" % (first, nick, rest)

    def event_of(eid):
        if eid not in events:
            places = {}
            for team, place in ((results.get(eid) or {}).get("team_places") or {}).items():
                places.setdefault(int(place), []).append(int(team))
            ordered = [places[p] for p in sorted(places)]
            won = ordered[0][0] if ordered else None
            events[eid] = ([[loc("#CSGO_TeamID_%d" % t, str(t)) for t in teams] for teams in ordered],
                           [player(eid, pl) for pl in players.values() if won is not None and isinstance(pl, dict)
                            and str(((pl.get("events") or {}).get(eid) or {}).get("team", "")) .lstrip("0") == str(won)])
        return events[eid]

    for did, item in (items.get("items") or {}).items():
        attrs = item.get("attributes") if isinstance(item, dict) else None
        model = attrs.get("pedestal display model") if isinstance(attrs, dict) else None
        if not isinstance(model, str) or not did.isdigit():
            continue
        name = loc(item.get("item_name"), "") or ""
        m = _NAME.match(name)
        if m is None:
            continue                                    # coins, pins and Pick'Em trophies
        ev = attrs.get("tournament event id")
        eid = str(ev.get("value") if isinstance(ev, dict) else ev or "")
        place, model = m.group(1), model.replace("\\", "/")
        teams, roster = event_of(eid)
        ranked = teams + [[]] * 4
        lines = []
        if "/trophy_cs2" in model:
            lines = [loc("#CSGO_Tournament_Event_NameShort_%s" % eid, m.group(2)), ranked[0][0] if ranked[0] else ""]
            if place == PLACES[0]:
                lines += (roster + [""] * 5)[:5]
            else:
                lines += [ranked[1][0] if ranked[1] else "", DIVIDER.join(ranked[2]), DIVIDER.join(ranked[3])]
        out[did] = {"name": name, "place": place, "event": eid, "label": m.group(2), "model": model,
                    "icon": (item.get("image_inventory") or "").replace("\\", "/"), "lines": lines,
                    "picture": picture_of(model, eid, place),
                    "about": " ".join(ranked[PLACES.index(place)] + (roster if place == PLACES[0] else []))}
    return out


def ordered(trophies):
    """[(item number, trophy)]: the newest event first, then by place."""
    return sorted(trophies.items(), key=lambda kv: (-int(kv[1]["event"] or 0), PLACES.index(kv[1]["place"])))


def part_of(t):
    """The entry of its event in the sidebar, under that of all trophies."""
    return "trophies/%s" % t["event"]


def events(trophies):
    """[(entry, name of the event)], the newest first."""
    return list(dict((part_of(t), t["label"]) for _did, t in ordered(trophies)).items())


def icon_of(t):
    """The picture of a trophy in the lists: the add-on's own, or the game's if there is none (see textures.icon_file)."""
    return "previews/%s|panorama/images/%s_png.vtex_c" % (t["picture"], t["icon"])
