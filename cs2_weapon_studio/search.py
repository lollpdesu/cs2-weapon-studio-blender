"""Text search of the browser: every word has to match, whatever the spelling (ak47 = AK-47, m4a1s = M4A1-S)."""

import re
import unicodedata

# names players use that aren't part of the weapon's own name
ALIASES = {
    "deagle": "deagle", "elite": "dualies", "hkp2000": "p2k", "ssg08": "scout", "sg556": "krieg", "taser": "taser",
    "hegrenade": "he frag nade", "flashbang": "flash nade", "smokegrenade": "smoke nade silver blue", "smokegrenade_t": "smoke nade orange", "decoy": "nade",
    "molotov": "molly fire nade", "incgrenade": "inc molly fire nade", "c4": "bomb", "sticker_backing": "loose sticker card paper square", "healthshot": "health shot syringe", "defuser": "defuser bomb pliers", "multimeter": "defuse kit bomb wires cable meter",
    "g3sg1": "auto", "scar20": "auto", "knife_butterfly": "bfk", "sawedoff": "sawed off",
}


def plain(text):
    """Lower case, without accents, everything that isn't a letter or digit as one space."""
    t = unicodedata.normalize("NFKD", text or "")
    t = "".join(c for c in t if not unicodedata.combining(c)).casefold()
    return re.sub(r"[\W_]+", " ", t).strip()


def hay(text):
    """What a text is searched in: its words, and the same without spaces."""
    p = plain(text)
    return p, p.replace(" ", "")


def words(query):
    return plain(query).split()


def matches(h, query_words):
    return all(w in h[0] or (len(w) > 2 and w in h[1]) for w in query_words)
