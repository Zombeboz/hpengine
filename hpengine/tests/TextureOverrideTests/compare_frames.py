#!/usr/bin/env python3
"""compare_frames.py A.png B.png [MAXFRACTION]: the fraction of pixels whose largest channel differs by more than 48.
Exit 1 when it exceeds MAXFRACTION (default 0.02). Used with packs of make_dds.py at two --side values (D-94: the
replacement's size never enters a UV, so both frames show the same surfaces; the remainder is filtering at edges)."""
import sys
from PIL import Image, ImageChops

a, b = (Image.open(p).convert('RGB') for p in sys.argv[1:3])
limit = float(sys.argv[3]) if len(sys.argv) > 3 else 0.02
if a.size != b.size:
    sys.exit(f'sizes differ: {a.size} {b.size}')
r, g, bl = ImageChops.difference(a, b).split()
worst = ImageChops.lighter(ImageChops.lighter(r, g), bl)
fraction = sum(worst.histogram()[49:]) / (a.size[0] * a.size[1])
print(f'{fraction:.4f} of the pixels differ (limit {limit})')
sys.exit(0 if fraction <= limit else 1)
