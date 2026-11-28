"""Read every shipped scene and building-structure bundle; export metadata, never assets."""
import argparse
import collections
import gc
import hashlib
import json
from pathlib import Path
import UnityPy


def inspect(path, detailed):
    env = UnityPy.load(str(path))
    objects = list(env.objects)
    gos, transforms, scripts, meshes, components = {}, {}, {}, {}, []
    errors = []
    def key(obj): return (obj.assets_file.name, obj.path_id)
    def ref(obj, value):
        if not value or not value.get('m_PathID'): return None
        return (obj.assets_file.name if not value.get('m_FileID') else 'external:' + str(value['m_FileID']), value['m_PathID'])
    allowed = {'GameObject', 'Transform', 'MonoScript'}
    if detailed: allowed |= {'Mesh', 'MeshFilter', 'MeshRenderer', 'BoxCollider', 'MeshCollider', 'MonoBehaviour'}
    for obj in objects:
        if obj.type.name not in allowed: continue
        try: data = obj.read_typetree()
        except Exception as exc:
            errors.append(dict(pathId=obj.path_id, type=obj.type.name, error=str(exc)[:200]))
            continue
        kind = obj.type.name
        if kind == 'GameObject': gos[key(obj)] = data
        elif kind == 'Transform': transforms[ref(obj, data['m_GameObject'])] = (key(obj), ref(obj, data['m_Father']), data)
        elif kind == 'MonoScript': scripts[key(obj)] = '.'.join(filter(None, (data.get('m_Namespace'), data.get('m_ClassName'))))
        elif kind == 'Mesh': meshes[key(obj)] = dict(name=data.get('m_Name'), bounds=data.get('m_LocalAABB'), submeshes=len(data.get('m_SubMeshes', [])))
        else: components.append((obj, data))
    by_transform = {v[0]: k for k, v in transforms.items()}
    def hierarchy(go):
        names, seen = [], set()
        while go in gos and go not in seen:
            seen.add(go); names.append(gos[go]['m_Name'])
            go = by_transform.get(transforms.get(go, (None, None))[1])
        return '/'.join(reversed(names))
    rows, counts = [], collections.Counter()
    for obj, data in components:
        go = ref(obj, data.get('m_GameObject'))
        kind = scripts.get(ref(obj, data.get('m_Script')), obj.type.name)
        counts[kind] += 1
        name = hierarchy(go)
        relevant = any(s in name.lower() for s in ('wall', 'door', 'window', 'partition', 'facade', 'entrance', 'glass'))
        if kind == 'InteriorElement': relevant = bool(data.get('type', 0) & 2)
        if not relevant and not any(s in kind for s in ('Door', 'Height', 'BuildingStructure', 'WallGrid')): continue
        trans = transforms.get(go, (None, None, {}))[2]
        row = dict(path=name, type=kind, pathId=obj.path_id, active=gos.get(go, {}).get('m_IsActive'),
                   position=trans.get('m_LocalPosition'), rotation=trans.get('m_LocalRotation'), scale=trans.get('m_LocalScale'))
        if kind == 'InteriorElement':
            row['fields'] = {k: data.get(k) for k in ('UUID', 'type', 'isExteriorWall', 'heightLevel', 'heightCutOutMin', 'heightCutOutMax', 'materialData', 'wallPaintingCollider', 'restOfColliders', 'doorController', 'floorNeighborTest', 'placementBlocked', 'shadowCasterPreserveMaterials')}
        elif obj.type.name == 'MeshFilter': row['mesh'] = meshes.get(ref(obj, data.get('m_Mesh')), data.get('m_Mesh'))
        elif obj.type.name == 'MonoBehaviour': row['fields'] = {k:v for k,v in data.items() if k not in ('m_GameObject', 'm_Script', 'm_Name')}
        elif obj.type.name == 'BoxCollider': row['fields'] = {k:data.get(k) for k in ('m_Center', 'm_Size', 'm_IsTrigger', 'm_Enabled')}
        elif obj.type.name == 'MeshCollider': row['fields'] = {k:data.get(k) for k in ('m_Mesh', 'm_IsTrigger', 'm_Enabled', 'm_Convex')}
        elif obj.type.name == 'MeshRenderer': row['materials'] = data.get('m_Materials')
        rows.append(row)
    names = collections.Counter(g['m_Name'] for g in gos.values())
    return dict(file=str(path), sha256=hashlib.sha256(path.read_bytes()).hexdigest(), objectCount=len(objects),
                gameObjectCount=len(gos), componentTypes=dict(counts), errors=errors, architecture=rows,
                architecturalNames={n:c for n,c in names.items() if any(s in n.lower() for s in ('wall','door','window','buildingstructure','glass','facade','entrance'))})


def main():
    parser=argparse.ArgumentParser(); parser.add_argument('--game', required=True); parser.add_argument('--out', required=True)
    args=parser.parse_args(); data=Path(args.game)/'Big Ambitions_Data'; out=Path(args.out); out.mkdir(parents=True, exist_ok=True)
    env=UnityPy.load(str(data/'globalgamemanagers'))
    build=next(o.read_typetree() for o in env.objects if o.type.name=='BuildSettings')
    build = {k:build[k] for k in ('scenes', 'm_Version', 'm_GraphicsAPIs') if k in build}
    (out/'build-settings.json').write_text(json.dumps(build, indent=2), encoding='utf-8')
    bundles=sorted((data/'StreamingAssets/aa/StandaloneWindows64/buildingstructures_assets_assets').rglob('*.bundle'))
    summaries=[]
    for path in bundles:
        result=inspect(path, True); name=path.name.split('.prefab')[0]
        (out/(name+'.json')).write_text(json.dumps(result, ensure_ascii=False, separators=(',',':')), encoding='utf-8')
        summaries.append({k:result[k] for k in ('file','sha256','objectCount','gameObjectCount','componentTypes','errors','architecturalNames')})
        print(name, result['componentTypes'].get('InteriorElement',0), 'elements;',len(result['errors']),'errors', flush=True); gc.collect()
    scenes=[]
    for path in sorted(data.glob('level*'), key=lambda p:p.name):
        if not path.name[5:].isdigit(): continue
        result=inspect(path, False); scenes.append(result)
        print(path.name,result['gameObjectCount'],'objects;',len(result['errors']),'errors', flush=True); gc.collect()
    report=dict(structures=summaries, scenes=scenes, scenePaths=build.get('scenes',build.get('m_Scenes',[])))
    (out/'inventory.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    print('COMPLETE',len(bundles),'structures',len(scenes),'scenes',flush=True)


if __name__=='__main__': main()
