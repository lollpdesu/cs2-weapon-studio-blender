"""The game's coins, medals, pins and badges, for the item list: what a player can show on their profile. Each kind has an
entry in the sidebar, most of them open once more (by event, year, season, operation).

Two kinds share a model. The Premier medals fill up to five bars in one of seven colours (attributes "premier season
clrs" and "premier season bars"). The coins for the makers of CS2 maps print the name of the map."""

import re

KEY = "coin:"               # an item's key in the lists: "coin:4987"
SHELVES = (("majorcoins", "Major Coins"), ("medals", "Service Medals"), ("premier", "Premier Medals"),
           ("operations", "Operation Coins"), ("pins", "Pins"), ("mapcoins", "Map Coins"), ("badges", "Badges"))
TIERS = (("bronze", "Bronze"), ("silver", "Silver"), ("gold", "Gold"), ("crystal", "Diamond"), ("platinum", "Diamond"))
# the game's colours of a Premier rating (client.dll, sRGB); the last one shows gold instead
COLOURS = (("Gray", (0.7686, 0.8157, 0.8745)), ("Light Blue", (0.549, 0.7765, 1.0)), ("Blue", (0.4157, 0.4902, 1.0)),
           ("Purple", (0.7569, 0.4, 1.0)), ("Pink", (0.9412, 0.2353, 1.0)), ("Red", (0.9216, 0.2941, 0.2941)), ("Gold", (1.0, 0.8431, 0.0)))
_MADE_OF = re.compile(r"^(?:Bronze|Silver|Gold|Diamond) | (?:Silver|Gold|Diamond)(?= Coin$)| Challenge(?= Coin$)")
_OPERATION = re.compile(r"(Operation .+?)(?: Challenge)? Coin$")


def key_of(did):
    return KEY + str(did)


def _attributes(item, prefabs, depth=0):
    out = {}
    for n in str(item.get("prefab") or "").split():
        if isinstance(prefabs.get(n), dict) and depth < 8:
            out.update(_attributes(prefabs[n], prefabs, depth + 1))
    if isinstance(item.get("attributes"), dict):
        out.update(item["attributes"])
    return out


def _of(item, key, prefabs, depth=0):
    """A value of the item, or of the prefabs it is made from."""
    if item.get(key):
        return item[key]
    for n in str(item.get("prefab") or "").split():
        if isinstance(prefabs.get(n), dict) and depth < 8:
            v = _of(prefabs[n], key, prefabs, depth + 1)
            if v:
                return v
    return ""


def build(items, tokens, loc, trophies, exists):
    """{item number: {"name", "shelf", "group", "group_name", "top", "label", "model", "icon", "order", and "colour" and
    "bars" (Premier) or "map" (the text on a CS2 map coin)}}. trophies: trophy_list.build(), for the names of the events.
    exists: is there a file of this path in the game."""
    prefabs, out = items.get("prefabs") or {}, {}
    events = {t["event"]: t["label"] for t in trophies.values()}
    for did, item in (items.get("items") or {}).items():
        if not isinstance(item, dict) or not did.isdigit() or did in trophies:
            continue
        attrs = _attributes(item, prefabs)

        def attr(name):
            v = attrs.get(name)
            return str((v.get("value") if isinstance(v, dict) else v) or "")
        model = attr("pedestal display model").replace("\\", "/")
        prefab, image = str(item.get("prefab") or ""), _of(item, "image_inventory", prefabs).replace("\\", "/")
        if not model or "/knife/" in model or not image:
            continue
        if not exists("panorama/images/%s_png.vtex_c" % image):
            continue                                    # a map that isn't out yet
        name = loc(_of(item, "item_name", prefabs), item.get("name", ""))
        file = model.rsplit("/", 1)[-1].rsplit(".", 1)[0]
        tier = next((n for n, (k, _l) in enumerate(TIERS) if "_" + k in file), -1)
        t = {"name": name, "group": "", "group_name": "", "top": TIERS[tier][1] if tier >= 0 else "", "label": _MADE_OF.sub("", name),
             "model": model, "icon": "panorama/images/%s_png.vtex_c" % image}
        rank = (max(tier, 0),)
        event = attr("tournament event id")
        season = re.match(r"season(\d+)_coin$", prefab)
        if event:
            t.update(shelf="majorcoins", group=event, group_name=events.get(event) or loc("#CSGO_Tournament_Event_NameShort_%s" % event, event))
            t["top"] = t["top"] or "Tokens"
            rank = (-int(event), "fantasy" in file, tier < 0, tier)
        elif prefab == "premier_season_coin":
            s, colour, bars = (int(attr(k) or 0) for k in ("premier season", "premier season clrs", "premier season bars"))
            look = "%s, %d bar%s" % (COLOURS[colour - 1][0], bars, "" if bars == 1 else "s") if 0 < colour <= len(COLOURS) else ""
            t.update(shelf="premier", group=str(s), group_name="Season %d" % s, top=look or "No bars", label=name, colour=colour, bars=bars)
            t["name"] += " (%s)" % look if look else ""
            rank = (-s, colour, bars)
        elif prefab == "prestige_coin":
            year = attr("prestige year")
            level = re.search(r"_(?:lvl)?(\d)$", file)
            level = int(level.group(1)) if level else 1
            t.update(shelf="medals", group=year, group_name=year, top="Level %d" % level, label=name)
            t["name"] += " (Level %d)" % level
            rank = (-int(year or 0), level)
        elif season:
            m = _OPERATION.search(name)
            t.update(shelf="operations", group=season.group(1), group_name=m.group(1) if m else name)
            rank = (-int(season.group(1)), tier)
        elif prefab in ("attendance_pin", "commodity_pin"):
            g = ("alyx", "Half-Life: Alyx") if "_alyx_" in file else ("genuine", "Genuine Pins") if prefab == "attendance_pin" else ("collectible", "Collectible Pins")
            t.update(shelf="pins", group=g[0], group_name=g[1], top="Genuine Pin" if prefab == "attendance_pin" else "Pin", label=name)
            t["name"] = ("Genuine " if prefab == "attendance_pin" else "") + name
            rank = (("collectible", "genuine", "alyx").index(g[0]),)
        elif prefab == "map_token":
            new = "/cs2_maptoken" in model
            t.update(shelf="mapcoins", group="cs2" if new else "csgo", group_name="CS2 Maps" if new else "CS:GO Maps", top="CS2 Map" if new else "CS:GO Map", label=name)
            if new:
                t["map"] = loc(item.get("map_name"), name.replace(" Map Coin", "")).upper()
            rank = (not new, name)
        elif "collectible_untradable_coin" in prefab:
            t.update(shelf="badges", top="Badge", label=name)
        else:
            continue                                    # the chicken's egg and feed
        shelf = [s for s, _n in SHELVES].index(t["shelf"])
        out[did] = (shelf, rank, int(did), t)
    ordered = sorted(out.items(), key=lambda kv: kv[1][:3])
    return {did: dict(t, order=n) for n, (did, (_s, _r, _d, t)) in enumerate(ordered)}


def part_of(t):
    """The entry of its group in the sidebar, under that of its kind."""
    return "%s/%s" % (t["shelf"], t["group"]) if t["group"] else ""


def groups(coins, shelf):
    """[(entry, name)] below a kind's own entry."""
    return list({part_of(t): t["group_name"] for t in sorted(coins.values(), key=lambda t: t["order"]) if t["shelf"] == shelf and t["group"]}.items())
