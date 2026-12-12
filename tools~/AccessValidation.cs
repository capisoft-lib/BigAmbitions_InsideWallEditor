using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.AI;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.InteriorElements;
using Object = UnityEngine.Object;

public static class AccessValidation
{
    public static void Run() => ShopValidation.RunAccess();
}

public static partial class ShopValidation
{
    public static void RunAccess() => RunFixtures("-accessCases", TestAccess);
    static object Instance(string type, params object[] args) => Activator.CreateInstance(T(type), All, null,args,null);
    static V Prop<V>(object obj,string name) => (V)obj.GetType().GetProperty(name,All).GetValue(obj);
    static IList Sequence(string type,params object[] values)
    {
        var list=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(T(type)));
        foreach(var v in values) list.Add(v);
        return list;
    }
    static void TestAccess(string name,bool baseline)
    {
        if(name=="graph") { TestGraph(); TestCorners(); return; }
        PrefabSize="ba:buildingsize_"+name[0];
        PrefabVersion=int.Parse(name.Substring(1));
        Prefab=(GameObject)typeof(InsideWallNativeValidation).GetMethod("LoadBuilding", All)
            .Invoke(null,new object[]{"buildingstructure"+name+".prefab"});
        StartRuntime("bflnt".Contains(name[0]));
        if(name[0]=='t')
        {
            if (!sizesLoaded) { LoadBuildingSizes(); sizesLoaded = true; }
            var fn=T("WallEditorRuntime").GetMethod("ResolveWallHeight",All);
            object[] arg={Root.transform.position.y};
            var expected=fn.Invoke(Runtime,arg);
            int runs=250;
            var timer=System.Diagnostics.Stopwatch.StartNew();
            long startBytes=GC.GetAllocatedBytesForCurrentThread();
            int bad=0;
            for(int i=0;i<runs;i++) if(!fn.Invoke(Runtime,arg).Equals(expected)) bad++;
            var alloc=GC.GetAllocatedBytesForCurrentThread()-startBytes;
            timer.Stop();
            Check(bad==0 && (float)expected>1,"consistent wall height");
            Debug.Log("TIMING "+name+" surfaces="+Native.Count()+" heightCalls="+runs+" timeMs="+timer.Elapsed.TotalMilliseconds+" bytes="+alloc+" height="+expected);
        }
        Manager.exitZones=Root.GetComponentsInChildren<ExitZone>().ToList();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var scan=T("WallEditorRuntime").GetMethod("ScanAccess",All);
        if (scan!=null)
        {
            var map=Call(Runtime,"ScanAccess",0);
            var sampleFloors=Native.Where(e=>e.IsFloor&&e.meshFilter?.sharedMesh!=null).ToArray();
            Check(map!=null && Prop<bool>(map,"HasExit"),name+" detects a native exit");
            int reached=Prop<int>(map,"Reached");
            Debug.Log("ACCESS "+name+" reachable="+reached+" samples="+Prop<int>(map,"Count")+" scanMs="+clock.ElapsedMilliseconds);
            var primary=sampleFloors.OrderBy(f=>Root.transform.InverseTransformPoint(f.transform.position).sqrMagnitude).First();
            Vector3 inside = primary.meshFilter.transform.TransformPoint(primary.meshFilter.sharedMesh.bounds.center);
            var filter = new NavMeshQueryFilter{agentTypeID=0, areaMask=NavMesh.AllAreas};
            if(Manager.exitZones.Count>0 && NavMesh.SamplePosition(inside,out var a,1f,filter) && NavMesh.SamplePosition(Manager.exitZones.First().transform.position,out var b,1.5f,filter))
            {
                var path=new NavMeshPath();
                NavMesh.CalculatePath(a.position,b.position,filter,path);
                Check(path.status==NavMeshPathStatus.PathComplete,name+" native exit path is complete");
                int insideIndex=(int)Call(map,"Nearest",Root.transform.InverseTransformPoint(a.position),.8f,false);
                Check(insideIndex>=0 && Prop<int[]>(map,"Routes")[insideIndex]>=0,name+" overlay agrees with native interior route");
            }
            if (name[0]!='t')
                Check(reached==((byte[])Get(map,"Tiles")).Count(t=>t==1),name+" connected rooms including shared hall");
            Check(reached>=24 && reached > sampleFloors.Length*1.35f,name+" accessible pedestrian graph");
            int[] routes=Prop<int[]>(map,"Routes");
            int start=Array.FindLastIndex(routes,v=>v>=0);
            int steps=0;
            while (steps<routes.Length && routes[start]!=start) {start=routes[start];steps++;}
            Check(steps<routes.Length && (bool)Call(map,"IsExit",start),name+" route ends on an exit");
            Call(Runtime,"DrawAccess",map,Array.FindLastIndex(routes,v=>v>=0),true);
            var view=Root.GetComponentsInChildren<MeshFilter>(true).Single(m=>m.gameObject.name=="InsideWallEditor routes");
            Check(view.sharedMesh.vertexCount>0 && view.GetComponent<Collider>()==null,name+" route overlay has no physical obstruction");
            var cached=Call(Runtime,"CachedAccess",0);
            Check(cached!=null && ReferenceEquals(cached,Call(Runtime,"CachedAccess",0)),name+" stable topology reused between cursor updates");
            Call(Runtime,"ResetAccess");
            Check(!view.gameObject.activeSelf && Get(Runtime,"_access")==null,name+" overlay and graph cleared after edit");
        }
        if (name[0]=='t' && scan!=null)
        {
            var upper=Call(Runtime,"ScanAccess",1);
            Check(upper!=null && Prop<bool>(upper,"HasExit") && Prop<int>(upper,"Reached")>10,
                name+" upper storey reaches a native stair landing");
        }
        if (name!="b1") return;
        Mode("Door");
        var walls=Native.Where(e=>e.gameObject.activeInHierarchy && (bool)Call(Runtime,"CanRemoveNative",e)
            && (bool)Static("NativeWallRemoval","IsPlainModule",e)).ToArray();
        var action=walls.Select(w=>Plan(w)).First(a=>a!=null);
        var original=Native.Count(e=>e!=null && e.gameObject.activeInHierarchy);
        var timings=new List<double>();
        int count=int.Parse(Arg("-iterations"));
        for(int i=0;i<count;i++)
        {
            clock.Restart();
            bool valid=action.Do() && Cells.Count(c=>Kind(c)=="Door")==1 && action.Undo() && Cells.Length==0;
            timings.Add(clock.Elapsed.TotalMilliseconds);
            Check(valid && Native.Count(e=>e!=null&&e.gameObject.activeInHierarchy)==original
                && !Root.GetComponentsInChildren<OffMeshLink>().Any(),name+" do and undo cycle "+(i+1));
        }
        timings.Sort();
        Debug.Log("TIMING cycleCount="+count+" medianMs="+timings[count/2]+" p95Ms="+timings[(int)((count-1)*.95)]);
        Check(Root.GetComponentsInChildren<Transform>(true).Count(t=>t.name.StartsWith("InsideWallEditor structures "))==1,"one live structure tree after repeated undo");
        var stack=new Stack<IRevertibleAction>();
        Mode("Window");
        foreach (var wall in Native.Where(w=>w!=null && (bool)Static("NativeWallRemoval","IsPerimeter",w)
            && (bool)Static("NativeArchitecture","IsExterior",w) && (bool)Static("NativeWallRemoval","IsPlainModule",w)).ToArray())
        {
            if (!wall.gameObject.activeInHierarchy) continue;
            var add=Plan(wall);
            if(add==null || !add.Do()) continue;
            stack.Push(add);
            if(stack.Count==3) break;
        }
        for(int i=0;i<count;i++)
        {
            var window=Cells.First(c=>Kind(c)=="Window");
            var move=Native.Where(w=>w!=null && w.gameObject.activeInHierarchy
                && (bool)Static("NativeWallRemoval","IsPerimeter",w)
                && (bool)Static("NativeArchitecture","IsExterior",w)
                && (bool)Static("NativeWallRemoval","IsPlainModule",w))
                .Select(w=>Plan(w,window)).FirstOrDefault(a=>a!=null);
            Check(move!=null && move.Do(),"move in extended history "+(i+1));
            stack.Push(move);
        }
        int length=stack.Count;
        Check(length>=3+count,"multiple independent windows for history");
        var snapshot=(string)Call(Data,"Write");
        foreach(var entry in stack) Check(entry.Undo(),"history undo");
        Check(Cells.Length==0,"history restores empty apartment edits");
        foreach(var entry in stack.Reverse()) Check(entry.Do(),"history redo");
        Check(snapshot==(string)Call(Data,"Write"),"window history restores identical serialized data");
        Debug.Log("TIMING history="+length);
    }

    static void TestCorners()
    {
        foreach(float height in new[]{3.5f,4.5f})
        for(int turn=0;turn<4;turn++)
        {
            var root=new GameObject("Lighting and corner test");
            try
            {
                root.transform.rotation=Quaternion.Euler(0,turn*90,0);
                InteriorElement Build(int axis)
                {
                    var c=Instance("WallCell");
                    Set(c,"axis",axis); Set(c,"height",height); Set(c,"span",1);
                    var built=Call(Architecture,"Build",root.transform,c,"corner"+axis,null,false);
                    return (InteriorElement)((IList)Get(built,"Elements"))[0];
                }
                var a=Build(0);var b=Build(1);
                var mesh=a.meshFilter.sharedMesh;
                var render=a.elementRenderer;
                var materials=render.sharedMaterials;
                var light=render.renderingLayerMask;
                var shadow=render.shadowCastingMode;
                var receive=render.receiveShadows;
                var probes=render.lightProbeUsage;
                var colliders=root.GetComponentsInChildren<Collider>(true).Length;
                string tag=height+"m / "+turn*90+"° ";
                using((IDisposable)Instance("NativeWallJunctions",root.transform,new[]{a,b},Array.Empty<InteriorElement>(),false))
                {
                    var joined=a.meshFilter.sharedMesh;
                    Check(joined!=mesh && joined.subMeshCount==mesh.subMeshCount,tag+"miter and paint submeshes");
                    Check(materials.SequenceEqual(render.sharedMaterials) && joined.uv.Length==joined.vertexCount
                        && joined.uv.All(v=>!float.IsNaN(v.x+v.y)&&!float.IsInfinity(v.x+v.y)),tag+"native materials and UVs");
                    Check(light==render.renderingLayerMask && probes==render.lightProbeUsage && shadow==render.shadowCastingMode
                        && receive==render.receiveShadows,tag+"light probes, masks and shadows preserved");
                    Check(root.GetComponentsInChildren<Collider>(true).Length==colliders,tag+"no new collision at joint");
                }
                Check(a.meshFilter.sharedMesh==mesh,tag+"corner restored");
            }
            finally{ Object.DestroyImmediate(root); }
        }
    }

    static void TestGraph()
    {
        var ramp = Instance("InteriorAccessMap",16,1,Vector3.zero,0);
        bool Sample(int index,Vector3 offset,bool gate) => (bool)Call(ramp,"AcceptSurface",index,offset,gate);
        var raised = Vector3.up*.51f;
        var gates = new List<Vector3>{new Vector3(13.07f,-.16f,20.60f)};
        bool Keep(Vector3 p) => (bool)Static("HouseNavigation","KeepPlotVertex",p,gates);
        Check(Keep(new Vector3(13.25f,.51f,20.75f)),"floor rebuild preserves sloping T12 entrance");
        Check(!Keep(raised) && !Keep(new Vector3(13.25f,3.5f,20.75f)),"no stair or upper floor copied into the yard");
        Check(!Sample(15,raised,false),"raised surface excluded away from a gate");
        Check(!Sample(15,raised+Vector3.right*.3f,true),"no horizontal snap across a wall at a gate");
        Check(!Sample(15,Vector3.up*.7f,true),"gate cannot reach another level");
        for (int i=0;i<16;++i)
        {
            Check(Sample(i,raised*(i/15f),true),"driveway surface "+i);
            if (i>0) Call(ramp,"Connect",i-1,i);
        }
        Call(ramp,"AddExit",new Vector3(7.5f,-.16f,0),2.5f);
        Call(ramp,"Seal");
        Check(Prop<int>(ramp,"Reached")==16,"route up the T12 driveway");
        Check(Mathf.Abs(((Vector3)Call(ramp,"SurfacePoint",15)).y-.51f)<.001f
            && ((Vector3)Call(ramp,"Point",15)).y==0,"arrows follow the ramp without moving the building plane");
        Call(ramp,"Evaluate",Sequence("WallCell"),new List<Bounds>{new Bounds(new Vector3(5,0,0),Vector3.one)});
        Check((bool)Call(ramp,"Traps",Vector3.zero),"blocked driveway still traps a resident");

        object Map(bool second)
        {
            var g=Instance("InteriorAccessMap",16,12,new Vector3(.25f,0,.25f),0);
            var tiles=(byte[])Get(g,"Tiles");
            for(int i=0;i<tiles.Length;i++)
            {
                tiles[i]=1;
                if(i%16!=0)Call(g,"Connect",i-1,i);
                if(i>=16)Call(g,"Connect",i-16,i);
            }
            Call(g,"AddExit",new Vector3(.25f,0,2.25f),1f);
            if(second)Call(g,"AddExit",new Vector3(7.75f,0,2.25f),1f);
            Call(g,"Seal");return g;
        }
        object Cell(float x,float z,int length,bool door=false)
        {
            var c=Instance("WallCell");
            Set(c,"axis",1);Set(c,"x",x);Set(c,"z",z);Set(c,"height",3.5f);Set(c,"span",length);
            if(door)Set(c,"kind",Enum.Parse(T("WallPieceKind"),"Door"));
            return c;
        }
        var build=T("WallEditorRuntime").GetMethods(All).Single(m=>m.Name=="BuildPath"&&m.GetParameters().Length==4);
        foreach(var end in new[]{new Vector3(3.41f,0,-1.92f),new Vector3(-2,0,3.54f),new Vector3(2,0,2),new Vector3(-6,0,2)})
        {
            var cells=((IEnumerable)build.Invoke(null,new object[]{new Vector3(-1.99f,0,-2.05f),end,3.5f,0})).Cast<object>().ToArray();
            Check(cells.Length>1 && cells.All(c=>Mathf.Approximately(Mathf.Repeat((float)Get(c,"x")*2,1),0)
                && Mathf.Approximately(Mathf.Repeat((float)Get(c,"z")*2,1),0)),"half-metre alignment "+end);
            Check(cells.Skip(1).Select((c,i)=>(Prop<Vector3>(c,"Start")-Prop<Vector3>(cells[i],"Start")-Prop<Vector3>(cells[i],"Delta")).sqrMagnitude).All(d=>d<.0001f),"continuous wall "+end);
        }
        object map=Map(false);
        var far=new Vector3(7.25f,0,2.25f);
        bool Trapped()=> (bool)Call(map,"Traps",far);
        Check(Prop<int>(map,"Reached")==192&&!Trapped(),"open room");
        var solid=Sequence("WallCell",Cell(4,0,6));
        Call(map,"Evaluate",solid);
        Check(Trapped() && Prop<int>(map,"Lost")>0,"newly isolated room containing a character");
        bool Safe(float height, object remaining) => (bool)Static("WallEditorRuntime","SafeAfterStairRemoval",far+Vector3.up*height,3.5f,remaining);
        Check(Safe(.01f,null),"ground floor occupant may remove last stair");
        Check(!Safe(1.7f,null),"refuse deletion while on stair flight");
        Check(!Safe(3.5f,null),"refuse last stair while upstairs");
        Check(!Safe(3.5f,map),"remaining stair behind a wall is not an alternative");
        Check(Safe(3.5f,Map(true)),"allow removal with another reachable landing");
        Check(!(bool)Call(map,"Traps",far+Vector3.up*3.5f),"different storey excluded");
        Call(map,"Evaluate",Sequence("WallCell",Cell(.5f,0,6)));
        Check(Prop<bool>(map,"LastExitLost"),"last exit sealed");
        Call(map,"Evaluate",Sequence("WallCell",Cell(4,0,2),Cell(4,3,3)));
        Check(!Trapped(),"one metre gap preserves access");
        Call(map,"Evaluate",Sequence("WallCell"),new List<Bounds>{new Bounds(new Vector3(4,0,3),new Vector3(.75f,1,6))});
        Check(Trapped(),"stairwell or railing can obstruct a passage");
        map=Map(false);
        Call(map,"SetInterior",new Bounds(new Vector3(6,0,3),new Vector3(4,1,6)));
        Call(map,"Evaluate",solid);
        Check(Prop<bool>(map,"LastExitLost"),"common hall alone is not a usable way out");
        map=Map(true);Call(map,"Evaluate",solid);
        Check(!Trapped() && !Prop<bool>(map,"LastExitLost"),"second independent exit preserves access");
        map=Map(false);
        Call(map,"Connect",6+16*4,9+16*4);
        Call(map,"Seal");Call(map,"Evaluate",solid);
        Check(Trapped(),"an old door bridge cannot bypass a planned wall");
        Call(map,"Evaluate",solid,null,Sequence("WallCell",Cell(4,2,1,true)));
        Check(!Trapped(),"relocated door provides a replacement path");
        Call(map,"Evaluate",Sequence("WallCell"));
        Check(!Trapped()&&Prop<int>(map,"Lost")==0,"clearing preview restores the graph");
    }
}
