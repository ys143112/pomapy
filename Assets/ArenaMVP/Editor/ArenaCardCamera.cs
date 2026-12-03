using System;
using System.IO;
using Pomapy;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

public static class ArenaCardCamera
{
    const string Art = "Assets/ArenaMVP/Art/UI/LocalCaptures/Resources/PomapyCaptures/";
    const int Cell = 320;

    [MenuItem("Pomapy/Art/Recapture Animal Portraits and Arena")]
    public static void Capture()
    {
        var animals = new FighterDefinition[6];
        foreach (var guid in AssetDatabase.FindAssets("t:FighterDefinition", new[] { "Assets/ArenaMVP/Data/Characters" }))
        {
            var entry = AssetDatabase.LoadAssetAtPath<FighterDefinition>(AssetDatabase.GUIDToAssetPath(guid));
            int slot = BattleView.PortraitIndex(entry.animalId);
            if (slot >= 0) animals[slot] = entry;
        }
        foreach (var animal in animals)
            if (!animal || !animal.prefab) throw new InvalidOperationException("촬영할 동물 프리팹을 찾을 수 없습니다.");

        var studio = new PreviewRenderUtility();
        var sheet = new Texture2D(3*Cell,2*Cell,TextureFormat.RGB24,false);
        try
        {
            var camera = studio.camera;
            camera.orthographic = true;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color32(65,99,96,255);
            camera.nearClipPlane = .01f;
            camera.allowHDR = false;
            studio.ambientColor = new Color(.43f,.46f,.47f);
            for (int i = 0; i < animals.Length; i++)
            {
                var actor = Spawn(studio,animals[i]);
                try
                {
                    Normalise(actor,Vector3.zero,Quaternion.identity,1f);
                    FramePortrait(camera,actor.GetComponent<MeshFilter>(),animals[i].animalId);
                    LightStudio(studio,camera.transform.rotation);
                    camera.farClipPlane = 10;
                    var shot = Photograph(studio,Cell,Cell);
                    try { sheet.SetPixels(i%3*Cell,(1-i/3)*Cell,Cell,Cell,shot.GetPixels()); }
                    finally { Object.DestroyImmediate(shot); }
                }
                finally { Object.DestroyImmediate(actor); }
            }
            sheet.Apply();
            var meadow = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/ArenaMVP/Prefabs/Arena/Creekside Clearing.prefab");
            if (!meadow) throw new InvalidOperationException("경기장 프리팹을 찾을 수 없습니다.");
            studio.InstantiatePrefabInScene(meadow);
            Normalise(Spawn(studio,animals[0]),new Vector3(.7f,0,-.6f),Quaternion.Euler(0,123,0),1.1f);
            Normalise(Spawn(studio,animals[5]),new Vector3(3.8f,0,0),Quaternion.Euler(0,-114,0),1.45f);
            camera.transform.rotation = Quaternion.Euler(20,0,0);
            camera.transform.position = new Vector3(.5f,.95f,0) - camera.transform.forward*15;
            camera.orthographicSize = 1.95f;
            camera.farClipPlane = 50;
            camera.backgroundColor = new Color32(162,205,205,255);
            LightStudio(studio,camera.transform.rotation);
            studio.lights[0].shadows = LightShadows.Soft;
            var banner = Photograph(studio,1440,480);
            try
            {
                Directory.CreateDirectory(Art);
                File.WriteAllBytes(Art+"Animal Portraits.png",sheet.EncodeToPNG());
                File.WriteAllBytes(Art+"Creekside Duel.png",banner.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(banner); }
        }
        finally { Object.DestroyImmediate(sheet); studio.Cleanup(); }
        AssetDatabase.Refresh();
        Debug.Log("포마피 동물 초상화와 경기장 배경을 촬영했습니다.");
    }

    static GameObject Spawn(PreviewRenderUtility studio, FighterDefinition animal)
    {
        var actor = studio.InstantiatePrefabInScene(animal.prefab);
        animal.ApplyCoat(actor);
        return actor;
    }

    static void LightStudio(PreviewRenderUtility studio, Quaternion view)
    {
        studio.lights[0].transform.rotation = view*Quaternion.Euler(32,-32,0);
        studio.lights[0].color = new Color(1f,.97f,.92f);
        studio.lights[0].intensity = 1.35f;
        studio.lights[1].transform.rotation = view*Quaternion.Euler(15,65,0);
        studio.lights[1].color = new Color(.86f,.93f,1f);
        studio.lights[1].intensity = .55f;
    }

    static void Normalise(GameObject actor, Vector3 ground, Quaternion facing, float height)
    {
        var animator = actor.GetComponent<Animator>();
        if (animator) animator.enabled = false;
        var body = actor.GetComponent<Renderer>();
        actor.transform.rotation = facing;
        actor.transform.localScale *= height/body.bounds.size.y;
        var bounds = body.bounds;
        actor.transform.position += ground - new Vector3(bounds.center.x,bounds.min.y,bounds.center.z);
    }

    static void FramePortrait(Camera camera, MeshFilter model, string animalId)
    {
        // The elephant's eyes are on the sides of a broad head. A more lateral view also shows its ears.
        float yaw = animalId == "elephant" ? 58 : animalId == "llama" ? 37 : 25;
        var towardCamera = Quaternion.Euler(-12,yaw,0)*Vector3.forward;
        var rotation = Quaternion.LookRotation(-towardCamera);
        var toView = Matrix4x4.Rotate(Quaternion.Inverse(rotation))*model.transform.localToWorldMatrix;
        var mesh = model.sharedMesh;
        using var data = MeshUtility.AcquireReadOnlyMeshData(mesh);
        using var vertices = new NativeArray<Vector3>(mesh.vertexCount,Allocator.Temp);
        data[0].GetVertices(vertices);
        var bounds = new Bounds(toView.MultiplyPoint3x4(vertices[0]),Vector3.zero);
        for (int v = 1; v < vertices.Length; v++) bounds.Encapsulate(toView.MultiplyPoint3x4(vertices[v]));
        camera.orthographicSize = Mathf.Max(bounds.extents.x,bounds.extents.y)*1.12f;
        camera.transform.SetPositionAndRotation(rotation*bounds.center+towardCamera*4,rotation);
    }

    static Texture2D Photograph(PreviewRenderUtility studio, int width, int height)
    {
        studio.BeginStaticPreview(new Rect(0,0,width,height));
        studio.Render(allowScriptableRenderPipeline:true);
        return studio.EndStaticPreview();
    }
}
