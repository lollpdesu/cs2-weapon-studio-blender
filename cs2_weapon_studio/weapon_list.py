"""The weapons the importer offers, grouped like the in-game buy menu.

key: (display name, folder under weapons/models/, inventory icon name under
panorama/images/econ/weapons/base_weapons/). Keys match the sticker add-on's weapon keys so a model
imported here is recognised there too (object property "cs2_weapon").
"""

CATEGORIES = [  # (identifier, name, description) for the Category menu
    ("PISTOLS", "Pistols", ""),
    ("SMGS", "SMGs", ""),
    ("RIFLES", "Rifles", ""),
    ("HEAVY", "Heavy", ""),
    ("KNIVES", "Knives", ""),
]

WEAPONS = {
    # pistols
    'cz75a': ('CZ75-Auto', 'cz75a', 'weapon_cz75a', 'PISTOLS'),
    'deagle': ('Desert Eagle', 'deagle', 'weapon_deagle', 'PISTOLS'),
    'elite': ('Dual Berettas', 'elite', 'weapon_elite', 'PISTOLS'),
    'fiveseven': ('Five-SeveN', 'fiveseven', 'weapon_fiveseven', 'PISTOLS'),
    'glock': ('Glock-18', 'glock18', 'weapon_glock', 'PISTOLS'),
    'hkp2000': ('P2000', 'hkp2000', 'weapon_hkp2000', 'PISTOLS'),
    'p250': ('P250', 'p250', 'weapon_p250', 'PISTOLS'),
    'revolver': ('R8 Revolver', 'revolver', 'weapon_revolver', 'PISTOLS'),
    'tec9': ('Tec-9', 'tec9', 'weapon_tec9', 'PISTOLS'),
    'usp_silencer': ('USP-S', 'usp_silencer', 'weapon_usp_silencer', 'PISTOLS'),
    'taser': ('Zeus x27', 'taser', 'weapon_taser', 'PISTOLS'),       # one model (stored as "body_hd")
    # SMGs
    'mac10': ('MAC-10', 'mac10', 'weapon_mac10', 'SMGS'),
    'mp5sd': ('MP5-SD', 'mp5sd', 'weapon_mp5sd', 'SMGS'),
    'mp7': ('MP7', 'mp7', 'weapon_mp7', 'SMGS'),
    'mp9': ('MP9', 'mp9', 'weapon_mp9', 'SMGS'),
    'bizon': ('PP-Bizon', 'bizon', 'weapon_bizon', 'SMGS'),
    'p90': ('P90', 'p90', 'weapon_p90', 'SMGS'),
    'ump45': ('UMP-45', 'ump45', 'weapon_ump45', 'SMGS'),
    # rifles
    'ak47': ('AK-47', 'ak47', 'weapon_ak47', 'RIFLES'),
    'aug': ('AUG', 'aug', 'weapon_aug', 'RIFLES'),
    'awp': ('AWP', 'awp', 'weapon_awp', 'RIFLES'),
    'famas': ('FAMAS', 'famas', 'weapon_famas', 'RIFLES'),
    'g3sg1': ('G3SG1', 'g3sg1', 'weapon_g3sg1', 'RIFLES'),
    'galilar': ('Galil AR', 'galilar', 'weapon_galilar', 'RIFLES'),
    'm4a1_silencer': ('M4A1-S', 'm4a1_silencer', 'weapon_m4a1_silencer', 'RIFLES'),
    'm4a4': ('M4A4', 'm4a4', 'weapon_m4a1', 'RIFLES'),
    'scar20': ('SCAR-20', 'scar20', 'weapon_scar20', 'RIFLES'),
    'sg556': ('SG 553', 'sg556', 'weapon_sg556', 'RIFLES'),
    'ssg08': ('SSG 08', 'ssg08', 'weapon_ssg08', 'RIFLES'),
    # heavy
    'm249': ('M249', 'm249', 'weapon_m249', 'HEAVY'),
    'mag7': ('MAG-7', 'mag7', 'weapon_mag7', 'HEAVY'),
    'negev': ('Negev', 'negev', 'weapon_negev', 'HEAVY'),
    'nova': ('Nova', 'nova', 'weapon_nova', 'HEAVY'),
    'sawedoff': ('Sawed-Off', 'sawedoff', 'weapon_sawedoff', 'HEAVY'),
    'xm1014': ('XM1014', 'xm1014', 'weapon_xm1014', 'HEAVY'),
    # knives (one model each, no CS2 / legacy variants; keys = item class without "weapon_")
    'knife': ('Knife (CT)', 'knife/knife_default_ct', 'weapon_knife', 'KNIVES'),
    'knife_t': ('Knife (T)', 'knife/knife_default_t', 'weapon_knife_t', 'KNIVES'),
    'bayonet': ('Bayonet', 'knife/knife_bayonet', 'weapon_bayonet', 'KNIVES'),
    'knife_survival_bowie': ('Bowie Knife', 'knife/knife_bowie', 'weapon_knife_survival_bowie', 'KNIVES'),
    'knife_butterfly': ('Butterfly Knife', 'knife/knife_butterfly', 'weapon_knife_butterfly', 'KNIVES'),
    'knife_css': ('Classic Knife', 'knife/knife_css', 'weapon_knife_css', 'KNIVES'),
    'knife_falchion': ('Falchion Knife', 'knife/knife_falchion', 'weapon_knife_falchion', 'KNIVES'),
    'knife_flip': ('Flip Knife', 'knife/knife_flip', 'weapon_knife_flip', 'KNIVES'),
    'knife_gut': ('Gut Knife', 'knife/knife_gut', 'weapon_knife_gut', 'KNIVES'),
    'knife_tactical': ('Huntsman Knife', 'knife/knife_tactical', 'weapon_knife_tactical', 'KNIVES'),
    'knife_karambit': ('Karambit', 'knife/knife_karambit', 'weapon_knife_karambit', 'KNIVES'),
    'knife_kukri': ('Kukri Knife', 'knife/knife_kukri', 'weapon_knife_kukri', 'KNIVES'),
    'knife_m9_bayonet': ('M9 Bayonet', 'knife/knife_m9', 'weapon_knife_m9_bayonet', 'KNIVES'),
    'knife_gypsy_jackknife': ('Navaja Knife', 'knife/knife_navaja', 'weapon_knife_gypsy_jackknife', 'KNIVES'),
    'knife_outdoor': ('Nomad Knife', 'knife/knife_outdoor', 'weapon_knife_outdoor', 'KNIVES'),
    'knife_cord': ('Paracord Knife', 'knife/knife_cord', 'weapon_knife_cord', 'KNIVES'),
    'knife_push': ('Shadow Daggers', 'knife/knife_push', 'weapon_knife_push', 'KNIVES'),
    'knife_skeleton': ('Skeleton Knife', 'knife/knife_skeleton', 'weapon_knife_skeleton', 'KNIVES'),
    'knife_stiletto': ('Stiletto Knife', 'knife/knife_stiletto', 'weapon_knife_stiletto', 'KNIVES'),
    'knife_canis': ('Survival Knife', 'knife/knife_canis', 'weapon_knife_canis', 'KNIVES'),
    'knife_widowmaker': ('Talon Knife', 'knife/knife_talon', 'weapon_knife_widowmaker', 'KNIVES'),
    'knife_ursus': ('Ursus Knife', 'knife/knife_ursus', 'weapon_knife_ursus', 'KNIVES'),
}


# Reload parts that lie next to the gun in the model's rest pose, by the bones they hang on: the import leaves them out.
LOOSE_PARTS = {
    'revolver': ("loader_handle", "loader_holder"),             # the speedloader
    'nova': ("shell",),                                         # inside the stock
    'xm1014': ("shell1", "shell2", "shell3", "shell4"),
}


def display(key):
    return WEAPONS[key][0]


def folder(key):
    return WEAPONS[key][1]


def icon_path(key):
    return "panorama/images/econ/weapons/base_weapons/%s_png.vtex_c" % WEAPONS[key][2]


def is_knife(key):
    return WEAPONS[key][3] == 'KNIVES'


def one_model(key):
    """Knives and the Zeus have a single model, the other weapons a CS2 and a legacy one."""
    return is_knife(key) or key == 'taser'


def in_category(cat):
    """Weapon keys of a category, sorted by display name."""
    return sorted((k for k, v in WEAPONS.items() if v[3] == cat), key=lambda k: WEAPONS[k][0].lower())


def key_for_classname(classname):
    """Key for an item class name such as "weapon_awp" or "weapon_knife_karambit" (M4A4 = "weapon_m4a1")."""
    name = (classname or "").lower()
    for k, v in WEAPONS.items():
        if v[2] == name:
            return k
    return None
