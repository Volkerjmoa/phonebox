"""The widget catalog as the agent serves it: agent/PhoneBox.Agent/widgets.json with the entries of the widget folders put in.

A widget family with a folder of its own (android/app/src/main/assets/www/widgets/<folder>/) keeps its entries in that
folder's widget.json. widgets.json holds {"type": "numpad", "folder": "numpad"} in the entry's place, so the order stays in
one file. Entries are copied as written. Catalog.Assemble in the agent does the same.
"""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
INDEX = ROOT / 'agent' / 'PhoneBox.Agent' / 'widgets.json'
FOLDERS = ROOT / 'android' / 'app' / 'src' / 'main' / 'assets' / 'www' / 'widgets'


def _entries(path):
    """[(entry, its text as written)] of a JSON file that holds a list of objects."""
    text, decoder, found = path.read_text(encoding='utf-8'), json.JSONDecoder(), []
    json.loads(text)  # the loop below skips commas without checking them; the agent refuses a file that is not valid JSON
    at = text.index('[') + 1
    while True:
        while text[at] in ' \t\r\n,': at += 1
        if text[at] == ']': return found
        entry, end = decoder.raw_decode(text, at)
        found.append((entry, text[at:end]))
        at = end


def widgets_json():
    """The full catalog, as JSON text."""
    full, used = [], set()
    for entry, text in _entries(INDEX):
        if 'folder' in entry:
            [text] = [t for e, t in _entries(FOLDERS / entry['folder'] / 'widget.json') if e['type'] == entry['type']]
            used.add((entry['folder'], entry['type']))
        full.append(text)
    listed = {(p.parent.name, e['type']) for p in FOLDERS.glob('*/widget.json') for e, _ in _entries(p)}
    assert listed == used, f'widget.json entries missing from widgets.json: {sorted(listed - used)}'
    return '[\n  ' + ',\n  '.join(full) + '\n]\n'


def widgets():
    """The full catalog, parsed."""
    return json.loads(widgets_json())
