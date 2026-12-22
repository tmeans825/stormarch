"""List what each Beat Trigger in a scene is wired to, with real object names. Read-only.

usage: python scene_wiring.py <scene.unity> [name filter regex]

Shows only values the scene overrides; anything not listed uses the Beat Trigger prefab's default.
Calls beyond the overridden array size are leftovers Unity ignores and are not printed.
Beat Triggers built as plain GameObjects (not prefab instances) are not listed.
"""
import re
import sys

BEAT_TRIGGER_PREFAB = '3421c31eb2a85754eb26786eb3dbb87c'
TYPES = {'0': 'player enters', '1': 'combat ends (onUnaggro)', '2': 'on enable'}
MOD = re.compile(r'propertyPath: (.*)\n\s+value: ?(.*)\n\s+objectReference: \{fileID: (-?\d+)')


def load(path):
    text = open(path, encoding='utf-8').read()
    blocks = {}
    for b in re.split(r'(?m)^--- ', text)[1:]:
        m = re.match(r'!u!(\d+) &(-?\d+)', b)
        blocks[m[2]] = (m[1], b)
    return blocks


def name_of(blocks, fid):
    """Object name for any fileID: GameObject, component, or stripped reference into a prefab instance."""
    if fid not in blocks:
        return '<missing %s>' % fid
    kind, b = blocks[fid]
    if kind == '1001':
        mods = {p: v for p, v, _ in MOD.findall(b)}
        return '%s [%s]' % (mods.get('m_Name', '<unnamed prefab instance>'),
                            {'0': 'inactive', '1': 'active'}.get(mods.get('m_IsActive'), 'prefab default'))
    inst = re.search(r'm_PrefabInstance: \{fileID: (\d+)\}', b)
    if inst and inst[1] != '0':
        return name_of(blocks, inst[1])
    if kind == '1':
        return '%s [%s]' % (re.search(r'm_Name: (.*)', b)[1],
                            'active' if 'm_IsActive: 1' in b else 'inactive')
    go = re.search(r'm_GameObject: \{fileID: (\d+)\}', b)
    return name_of(blocks, go[1]) if go else '<%s>' % fid


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    blocks = load(sys.argv[1])
    wanted = re.compile(sys.argv[2] if len(sys.argv) > 2 else '', re.I)
    for fid, (kind, b) in blocks.items():
        if kind != '1001' or not re.search(r'm_SourcePrefab: \{[^}]*' + BEAT_TRIGGER_PREFAB, b):
            continue
        name = name_of(blocks, fid)
        if not wanted.search(name):
            continue
        mods = {p: (v.strip(), o) for p, v, o in MOD.findall(b)}

        def val(path, default):
            return mods.get(path, (default, '0'))[0]
        print('\n%s  (&%s)' % (name, fid))
        t = val('type', '0')
        print('  fires: %s, delay (s): %s, autoDeactivate: %s' % (
            TYPES.get(t, t), val('delayForInvoke', 'prefab default'), val('autoDeactivate', 'prefab default')))
        need = 'enemiesThatMustBeDead.Array.'
        for i in range(int(val(need + 'size', '0'))):
            print('  needs dead: ' + name_of(blocks, mods.get(need + 'data[%d]' % i, ('', '0'))[1]))
        calls = 'eventToTrigger.m_PersistentCalls.m_Calls.Array.'
        for i in range(int(val(calls + 'size', '1'))):
            c = calls + 'data[%d].' % i
            target = mods.get(c + 'm_Target', ('', '0'))[1]
            arg = ''
            if val(c + 'm_Mode', '6') == '6':
                arg = {'0': 'false', '1': 'true'}.get(val(c + 'm_Arguments.m_BoolArgument', ''), 'prefab default')
            print('  -> %s.%s(%s)' % ('<none>' if target == '0' else name_of(blocks, target),
                                      val(c + 'm_MethodName', '<prefab default>'), arg))


if __name__ == '__main__':
    main()
