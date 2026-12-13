#!/usr/bin/env python3
"""Lists the NuGet packages that ship with Glasstake and their licenses, from a real restore.

Run after restoring the shipped programs for the installer's runtime (see MIGRATION.md):
    python3 fresh-repo/list-licenses.py [<repository root>]
Reads <root>/*/obj/project.assets.json (runtime-specific targets only, test and sample projects skipped) and the
license, project URL and copyright of each package from its .nuspec in the NuGet cache.
"""
import glob, json, os, re, sys

root = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), '..')
cache = os.environ.get('NUGET_PACKAGES') or os.path.expanduser('~/.nuget/packages')
packages = {}
for assets in glob.glob(os.path.join(root, '*', 'obj', 'project.assets.json')):
    project = os.path.basename(os.path.dirname(os.path.dirname(assets)))
    if 'Tests' in project or 'Sample' in project:
        continue
    for target, libs in json.load(open(assets, encoding='utf-8'))['targets'].items():
        if '/' not in target:  # only the runtime-specific graph (what a self-contained publish copies)
            continue
        for name, lib in libs.items():
            if lib.get('type') != 'package':
                continue
            files = [f for kind in ('runtime', 'native', 'runtimeTargets') for f in lib.get(kind, {}) if not f.endswith('_._')]
            if files:
                packages.setdefault(name, set()).add(project)

def field(text, pattern):
    m = re.search(pattern, text)
    return m.group(1).strip() if m else ''

print('| Package | License | Copyright | Project URL | Used by |')
print('| --- | --- | --- | --- | --- |')
for key in sorted(packages, key=str.lower):
    name, version = key.split('/')
    nuspec = glob.glob(os.path.join(cache, name.lower(), version.lower(), '*.nuspec'))
    text = open(nuspec[0], encoding='utf-8').read() if nuspec else ''
    license = field(text, r'<license type="\w+"[^>]*>([^<]+)<') or field(text, r'<licenseUrl>([^<]+)<') or 'UNKNOWN'
    print(f"| {name} {version} | {license} | {field(text, r'<copyright>([^<]+)<')} | "
          f"{field(text, r'<projectUrl>([^<]+)<')} | {', '.join(sorted(packages[key]))} |")
