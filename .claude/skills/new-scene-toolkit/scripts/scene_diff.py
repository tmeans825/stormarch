"""Compare two versions of a scene/prefab block by block, to prove an edit touched only what it should. Read-only.

usage: python scene_diff.py <before.unity> <after.unity>

Exits 1 if either file has duplicate fileIDs, or the new file refers to a missing one that the old file didn't.
"""
import re
import sys

from scene_wiring import name_of


def load(path):
    text = open(path, encoding='utf-8', newline='').read()
    blocks, dupes = {}, []
    for b in re.split(r'(?m)^--- ', text)[1:]:
        m = re.match(r'!u!(\d+) &(-?\d+)', b)
        if m[2] in blocks:
            dupes.append(m[2])
        blocks[m[2]] = (m[1], b)
    # a local reference has no guid; {fileID: 0} is "none"
    refs = set(re.findall(r'\{fileID: (-?\d+)\}', text)) - {'0'}
    return blocks, dupes, refs - set(blocks)


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    (a, dup_a, miss_a), (b, dup_b, miss_b) = load(sys.argv[1]), load(sys.argv[2])
    print('blocks: %d -> %d' % (len(a), len(b)))
    for label, ids, src in (('added', [i for i in b if i not in a], b),
                            ('removed', [i for i in a if i not in b], a),
                            ('changed', [i for i in a if i in b and a[i] != b[i]], b)):
        print('%s: %d' % (label, len(ids)))
        for i in ids:
            print('  !u!%s &%s  %s' % (src[i][0], i, name_of(src, i)))
    broken = miss_b - miss_a
    if dup_a or dup_b:
        print('DUPLICATE fileIDs: before %s, after %s' % (dup_a, dup_b))
    if broken:
        print('NEW references to missing fileIDs: %s' % sorted(broken))
    sys.exit(1 if dup_a or dup_b or broken else 0)


if __name__ == '__main__':
    main()
