#!/usr/bin/env python3
"""Renders the builtins the TDM closure calls that this build has not ported, grouped for assignment.

Input: the unported call-site lines of `BlackOps2CSharpTests server <install> <map> --standin <dir> --needs=<calls.tsv>
--needs-out=<unported.tsv>`, where calls.tsv comes from `T6ContentTests gsc <install> <map> --standin <_globallogic.gsc>
--dump-calls=<calls.tsv>` (the import closure of TDM on the map, the stand-in included; one line per call site:
kind F/R/M, name, t6mp handler, builtin type, min, max, script file, parameter count, in-devblock).

Usage: python Tools/gsc_builtin_needs.py UNPORTED.tsv [--weapon | --not-weapon] [--stopped HANDLER ...]
"""
import argparse
import collections
import re

WEAPON_WORDS = re.compile(
    r'weapon|ammo|attachment|clip|fusetime|firetime|dualwield|precacheitem|^giveweapon|^takeweapon|^switchto|'
    r'^getitemattachment|^getbaseweapon|^isitemrestricted|^getreffromitemindex|^getdefaultclassslot|watcher|'
    r'retrievable|droppedweapons|^itemweaponsetammo|^magicbullet|^setspawnweapon|^dropitem|^getcurrentoffhand|'
    r'^hasweapon|^dropweapon|^dropoffhand|^offhand|^grenade|^missile|^startfire|^stopfire|^takeallweapons|^canspawn')


def load(path):
    """name -> [kind, handler, type, min, max, {file: set(paramcounts)}]"""
    out = collections.OrderedDict()
    for line in open(path, encoding='utf-8'):
        f = line.rstrip('\n').split('\t')
        if len(f) < 9:
            continue
        kind, name, handler, typ, lo, hi, file, params, dev = f[:9]
        key = ('M' if kind == 'M' else 'F', name)
        entry = out.setdefault(key, [kind, handler, typ, lo, hi, collections.defaultdict(set)])
        entry[5][file].add(int(params))
    return out


def short(path):
    return path.replace('maps/mp/', '').replace('.gsc', '')


def render(entries, title):
    rows = []
    for (k, name), (kind, handler, typ, lo, hi, files) in sorted(entries.items(), key=lambda kv: kv[0][1]):
        sites = ', '.join('%s (%s)' % (short(f), '/'.join(str(p) for p in sorted(ps))) for f, ps in sorted(files.items()))
        rows.append('| `%s` | %s | %s | %s-%s | %d | %s |' % (
            name, 'method' if k == 'M' else 'function', handler, lo, '*' if hi == '2147483647' else hi, len(files), sites))
    return '\n'.join(['### %s (%d)' % (title, len(rows)), '',
                      '| builtin | kind | t6mp handler | args min-max | files | call sites: file (arguments passed) |',
                      '|---|---|---|---|---|---|'] + rows) + '\n'


AREAS = [
    ('dev-only (print, assert, debug draw)', r'^(print|println|print3d|assert|assertmsg|line|box|circle|sphere|debugstar|adddebugcommand)$'),
    ('sound and rumble', r'sound|rumble|loopsound|stoploopsound|playbattlechatter'),
    ('fx, camera, screen effects, vision', r'fx|earthquake|blur|fov|vision|fog|shellshock|infrared|depthoffield|slowmotion|camera|viewkick|resetfov|highlight|flashbang|burn|tanning|poison|ghost'),
    ('traces, physics, contents', r'trace|physics|contents|sightconetrace|damageconetrace|touching|depthin|gravity|angularvelocity|velocity|ragdoll|launch'),
    ('vehicles, turrets, helicopters', r'veh|turret|heli|seat|occupant|gunner|rotor|hover|jitter|brake|plane|shootturret|riotshield|carryturret|usevehicle|pitchroll|physacceleration'),
    ('AI, pathnodes, goals, bots', r'node|path|goal|actor|negotiat|^bot|cover|lookat|targetyaw|targetentity|threat|enemies|friendlies|movemode|traversemode|orientmode|animstate|animtree|aimanim|dangerous|neargoal|speed$|getspeed|^target_|testclient|ishostforbots|useanimtree|turningability|yawspeed|stoppath|startpath'),
    ('spawn system and spawn points', r'spawnpoint|influencer|^spawn|placespawn|predictspawn|spawnprotection|telefrag|setspawnclientflag'),
    ('entity creation, link, motion, ownership', r'^(spawn|delete|attach|detach|detachall|linkto|unlink|moveto|rotateyaw|setorigin|teleport|forceteleport|launch|setmodel|showpart|setowner|setteam|getentity|getentnum|getorigin|getangles|setcontents|setcandamage|setmaxhealth|setnormalhealth|useby|usebuttonpressed|makeusable|makeunusable|setvisibletoplayer|setvisibletoall|setinvisible|clientclaimtrigger|clientreleasetrigger|releaseclaimedtrigger|setteamfortrigger|setexcludeteam|setignoreent|setperkfortrigger|enablelinkto|setentityowner|clearentityowner|setenemymodel|setmode|setscriptmoverflag|setclientflag|clearclientflag|getclientflag|gettag|getcentroid|getpointinbounds|getmaxs|setforcenocull|setdefaultdroppitch|touching|istouching|target|getcorpseanim|hasperk|setperk|unsetperk|clearperks|dodamage|finish.*damage|radiusdamage|detonate|suicide|cloneplayer|magicgrenade|throwgrenade|makegrenadedud|dropscavengeritem)',),
    ('stats, recording, matchmaking, session', r'record|stats|xuid|guid|achievement|gamehistory|incrementcounter|skillupdate|nemesis|leagueteam|bbclasschoice|changeadvertised|endlobby|hostmigration|starthostmigration|localprofile|matchrecorder|gamerep|demo|isbonuscard|isitemlocked|getloadoutitem|loadoutperks|pregameclass|calcplayeroptions|setplayerrenderoptions|nextplayerrenderoption|giveachievement|kick|ban|exitlevel|map_restart|ishost|precacheleaderboards|getdefaultclassslot'),
    ('player state, input and controls', r'button|^press|stance|sprint|freezecontrols|ismantling|isonground|isonladder|isfiring|isreloading|ismeleeing|isusingoffhand|isthrowinggrenade|playerads|isinvehicle|setplayerangles|getplayerangles|getplayercamera|getplayerviewheight|geteye|getstance|setstance|movespeed|setmovespeedscale|setactionslot|setentertime|setcurrentspectatorclient|getshootatpos|takeplayercontrol|playerlinkto|playerlinkedoffset|playerlinkedset|setvisionsetforplayer|useservervisionset|setdrawinfrared|enableaimassist|laser|startfiring|stopfiring|fakefire|finishmeleehit|isremotecontrolling|isplayeronsamemachine|directionalhit|sendfaceevent|isempjammed|setempjammed|gpsjammer|spawnprotection|needsrevive|startpoisoning|stoppoisoning|starttanning|stopburning|setburn|setflashbanged|getflashbanged|setdamagestage|setminimap|sethighlighted|sethintlowpriority|disableusability|enableusability|disabledeathstreak|enabledeathstreak|setriotshieldfailhint|canplace|canplayer|iscarryingturret|stopcarryturret|setturretcarried|detachshieldmodel|clearstowed'),
]


def area_of(name):
    for title, rx in AREAS:
        if re.search(rx, name):
            return title
    return 'other'


def render_areas(entries):
    groups = collections.OrderedDict((t, {}) for t, _ in AREAS)
    groups['other'] = {}
    for k, v in entries.items():
        groups[area_of(k[1])][k] = v
    out = []
    for title, g in groups.items():
        if g:
            out.append(render(g, title))
    return '\n'.join(out)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('unported')
    ap.add_argument('--weapon', action='store_true')
    ap.add_argument('--not-weapon', action='store_true')
    ap.add_argument('--areas', action='store_true', help='the non-weapon builtins grouped by subsystem')
    a = ap.parse_args()
    entries = load(a.unported)
    weapon = {k: v for k, v in entries.items() if WEAPON_WORDS.search(k[1])}
    rest = {k: v for k, v in entries.items() if k not in weapon}
    if a.areas:
        print(render_areas(rest))
    elif a.weapon:
        print(render(weapon, 'weapon family'))
    elif a.not_weapon:
        print(render(rest, 'everything else'))
    else:
        print(render(weapon, 'weapon family'))
        print(render(rest, 'everything else'))


if __name__ == '__main__':
    main()
