"""1.7.0 Draft Super test stand-ins (TEST payload only; a sandbox H2EK). One script, four tools, chosen by the first argument the payload copy passes... no: by
the file name the payload ships it under -- every copy is this same file, so the tool is told by the file's own name:
    modern/fake_gpu_bake.py          run by the fake modern_pt.exe  (--check-dxr | --run FARM)
    build_vertdir.py                 (FARM --stamp)
    engine_v373/v043-tagwriter/lm_tagwriter.py   (--run-dir --skeleton --stage --bsp --scenario --tags-root --tool --threads --lightmap-name [--stitch-seams])
    tagchain/tagchain_app.py         (the chain driver: --tags --scenario --bsp --quality --farm --sbroot --name --inst --root --jobs [--modern] ...)
Every call is appended to <H2EK>\\GPU Work\\fake_calls.log as one JSON line {tool, argv, cwd, env flags}. Knobs: <H2EK>\\GPU Work\\fake_control.txt lines
"draft_chain=fail", "draft_pt=fail", "draft_vertdir=fail", "draft_writer=fail", "draft_writer=nostage", "draft_writer=6". The DXR answer: the payload variant that sets
NO_DXR = 1 below makes --check-dxr print "DXR-CHECK none: ..." and exit 1. Never a GPU, never the tool. Stdlib only."""
import argparse
import hashlib
import json
import os
import sys

NO_DXR = 0
NAME = os.path.basename(os.path.abspath(__file__)).lower()
try:
    sys.stdout.reconfigure(encoding='utf-8', line_buffering=True)
except Exception:
    pass


def work_dir(root=None):
    w = os.environ.get('H2LM_WORK')
    if w:
        return w
    if root:
        return os.path.join(root, 'GPU Work')
    return None


def log_call(tool, root=None):
    w = work_dir(root)
    if not w:
        return None
    os.makedirs(w, exist_ok=True)
    with open(os.path.join(w, 'fake_calls.log'), 'a', encoding='utf-8', newline='') as f:
        f.write(json.dumps(dict(tool=tool, argv=sys.argv, cwd=os.getcwd(), h2lm_root=os.environ.get('H2LM_ROOT'), has_gpulm=any(k.upper().startswith('GPULM_') for k in os.environ))) + '\n')
    return w


def control(w):
    p = os.path.join(w, 'fake_control.txt') if w else None
    return open(p, encoding='utf-8').read() if p and os.path.exists(p) else ''


def md5(p):
    return hashlib.md5(open(p, 'rb').read()).hexdigest()


def chain():
    ap = argparse.ArgumentParser()
    for a in ('--tags', '--scenario', '--bsp', '--quality', '--farm', '--sbroot', '--name', '--inst', '--root', '--jobs', '--marker', '--scratch', '--photons', '--mc'):
        ap.add_argument(a)
    for a in ('--overlap', '--probe-ready', '--modern'):
        ap.add_argument(a, action='store_true')
    a, _ = ap.parse_known_args()
    w = log_call('tagchain', a.root)
    if 'draft_chain=fail' in control(w):
        print('TAGCHAIN-FAILED: fake chain failure (on purpose)')
        return 1
    if 'draft_chain=warn' in control(w):
        print('TAGCHAIN-WARN 05_lightproto: [bitmaps2d] *** re-processed bitmap group NOT modelled (type 1, keyed plate False, held format 10): X:\\tags\\wall.bitmap '
              '-- its tag pixels are decoded instead, which is NOT what the tool holds')
        print('TAGCHAIN-WARN 07_other: *** a warning the app does not know')
    os.makedirs(os.path.join(a.farm, 'skeleton'), exist_ok=True)
    with open(os.path.join(a.farm, 'skeleton', 'skel.txt'), 'w') as f:
        f.write('fake skeleton')
    with open(os.path.join(a.farm, 'chain_run.json'), 'w') as f:
        json.dump(dict(modern=a.modern, quality=a.quality, scenario=a.scenario, bsp=a.bsp), f)
    if not a.modern:      # the complete chain: the bake program can run on the folder; with --probe-ready the probe pass too
        with open(os.path.join(a.farm, 'capture_id.json'), 'w') as f:
            json.dump(dict(soup_crc32='0000D4AF', stamped_by='fake chain'), f)
        for n in ('sky_tex_hi.bin', 'lp_globals.bin') if a.probe_ready else ():
            with open(os.path.join(a.farm, n), 'w') as f:
                f.write('fake')
    print('chain: fake run folder made in %s (modern=%s)' % (a.farm, a.modern))
    print('TAGCHAIN-DONE fake')
    return 0


def modern_pt():
    argv = sys.argv[1:]
    w = log_call('modern_pt')
    if '--check-dxr' in argv:
        if NO_DXR:
            print('DXR-CHECK none: no adapter with DXR tier 1.1 (fake)')
            return 1
        print('DXR-CHECK ok: FAKE GPU (8.0 GB), DXR tier 1.1')
        return 0
    if '--run' in argv:
        farm = argv[argv.index('--run') + 1]
        if 'draft_pt=fail' in control(w):
            print('modern_pt: fake failure (on purpose)')
            return 1
        if not os.path.isfile(os.path.join(farm, 'chain_run.json')):
            print('modern_pt: no run folder in %s' % farm)
            return 2
        with open(os.path.join(farm, 'pt_done.txt'), 'w') as f:
            f.write('pt ok')
        print('TOTAL-MS 1.0')
        return 0
    print('modern_pt: usage')
    return 2


def vertdir():
    w = log_call('build_vertdir')
    farm = sys.argv[1]
    if 'draft_vertdir=fail' in control(w):
        print('build_vertdir: fake failure (on purpose)')
        return 1
    if not os.path.isfile(os.path.join(farm, 'pt_done.txt')):
        print('build_vertdir: the path tracer has not run in %s' % farm)
        return 2
    with open(os.path.join(farm, 'vertdir.bin'), 'wb') as f:
        f.write(b'vd')
    print('build_vertdir: ok (stamp=%s)' % ('--stamp' in sys.argv))
    return 0


def tagwriter():
    ap = argparse.ArgumentParser()
    for a in ('--run-dir', '--skeleton', '--stage', '--bsp', '--scenario', '--tags-root', '--tool', '--threads', '--lightmap-name'):
        ap.add_argument(a)
    ap.add_argument('--stitch-seams', action='store_true')
    ap.add_argument('--exact-vertex-lighting', action='store_true')
    a = ap.parse_args()
    root = os.path.dirname(a.tags_root.rstrip('\\/')) if a.tags_root else None
    w = log_call('lm_tagwriter', root)
    c = control(w)
    if 'draft_writer=fail' in c:
        print('lm_tagwriter: fake failure (on purpose)')
        return 3
    if 'draft_writer=6' in c:
        print('lm_tagwriter: fake page over 4096')
        return 6
    if not os.path.isfile(os.path.join(a.run_dir, 'vertdir.bin')):
        print('lm_tagwriter: no vertdir.bin in %s' % a.run_dir)
        return 2
    os.makedirs(a.stage, exist_ok=True)
    if 'draft_writer=nostage' in c:
        print('lm_tagwriter: wrote nothing (fake)')
        return 0
    leaf = a.lightmap_name.replace('/', '\\').split('\\')[-1]
    outs = {}
    for n in ('%s.scenario_structure_lightmap' % leaf, '%s_bitmaps.bitmap' % leaf, '%s_truecolor_bitmaps.bitmap' % leaf):
        p = os.path.join(a.stage, n)
        with open(p, 'wb') as f:
            f.write(('FAKE DRAFT %s stitch=%s' % (n, a.stitch_seams)).encode('ascii'))
        outs[n] = dict(path=p, md5=md5(p), size=os.path.getsize(p))
    with open(os.path.join(a.stage, 'tagw_report.json'), 'w') as f:
        json.dump(dict(writer='fake-draft', status='written', outputs=outs, stitch=a.stitch_seams), f, indent=2)
    print('lm_tagwriter: stage written %s' % a.stage)
    return 0


if __name__ == '__main__':
    if NAME == 'fake_gpu_bake.py':
        sys.exit(modern_pt())
    elif NAME == 'build_vertdir.py':
        sys.exit(vertdir())
    elif NAME == 'lm_tagwriter.py':
        sys.exit(tagwriter())
    elif NAME == 'tagchain_app.py':
        sys.exit(chain())
    print('fake_draft_tools: unknown name ' + NAME)
    sys.exit(9)
