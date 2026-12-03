using System.Collections.Generic;
using UnityEngine;

namespace Pomapy
{
    [System.Serializable]
    internal sealed class BuildClips
    {
        public AnimationClip boltThrow, plant, brace, slash;
    }

    // These extra clips animate sockets above the vendor model so all six animals share the casts.
    internal sealed class BuildMotion
    {
        readonly Transform rig, gear, shieldArm, swordArm;
        readonly Material material;
        readonly List<Mesh> equipmentMeshes = new List<Mesh>();
        readonly BuildClips clips;

        public Transform Body { get; }

        public BuildMotion(Transform visual, Material material, BuildClips clips)
        {
            this.material = material;
            this.clips = clips;
            rig = Joint("Build motion", visual);
            Body = Joint("Body", rig);
            gear = Joint("Knight equipment", Body);
            var shieldSocket = Joint("Shield socket", gear);
            shieldSocket.localPosition = new Vector3(-.40f,.65f,.19f);
            shieldArm = Joint("Shield arm", shieldSocket);
            var swordSocket = Joint("Sword socket", gear);
            swordSocket.localPosition = new Vector3(.43f,.55f,.30f);
            swordArm = Joint("Sword arm", swordSocket);
            gear.gameObject.SetActive(false);
        }

        static Transform Joint(string name, Transform parent)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            return t;
        }

        public void Show(Seat seat, float now)
        {
            bool knight = seat.skill == SkillBuild.Knight;
            if (knight && equipmentMeshes.Count == 0) ForgeEquipment();
            if (gear.gameObject.activeSelf != knight) gear.gameObject.SetActive(knight);
            Body.localPosition = Vector3.zero;
            Body.localRotation = Quaternion.identity;
            if (seat.lastSkillTick >= 0 && SkillBuilds.Active(seat.skill))
            {
                float age = (now - seat.lastSkillTick) / MatchController.Hz;
                var clip = knight ? clips.brace : SkillBuilds.Projectile(seat.skill) ? clips.boltThrow : clips.plant;
                if (clip && age >= 0 && age <= clip.length)
                    clip.SampleAnimation(knight ? shieldArm.gameObject : Body.gameObject, age);
                else if (knight) ResetSocket(shieldArm);
            }
            else if (knight) ResetSocket(shieldArm);
            if (knight)
            {
                float age = (now - Mathf.Max(seat.lastMeleeTick, seat.lastMiss)) / MatchController.Hz;
                if (clips.slash && age >= 0 && age <= clips.slash.length) clips.slash.SampleAnimation(swordArm.gameObject, age);
                else ResetSocket(swordArm);
            }
        }

        static void ResetSocket(Transform t)
        {
            t.localRotation = Quaternion.identity;
            t.localPosition = Vector3.zero;
        }

        // Convex, double-sided silhouettes with extruded edges. No physics colliders are needed.
        void Plate(Transform parent, string name, Vector2[] outline, Vector3 position, float depth, Color color, Vector3 scale)
        {
            int n = outline.Length;
            var vertices = new Vector3[n*2];
            var triangles = new List<int>();
            for (int i = 0; i < n; i++)
            {
                vertices[i] = new Vector3(outline[i].x, outline[i].y, -depth);
                vertices[n+i] = new Vector3(outline[i].x, outline[i].y, depth);
                int j = (i+1) % n;
                triangles.AddRange(new[]{ i,j,n+j, i,n+j,n+i });
                if (i > 0 && i < n-1) triangles.AddRange(new[]{ 0,i+1,i, n,n+i,n+i+1 });
            }
            var mesh = new Mesh { name = name, vertices = vertices, triangles = triangles.ToArray() };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            equipmentMeshes.Add(mesh);
            var part = Joint(name, parent);
            part.localPosition = position;
            part.localScale = scale;
            part.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            var props = new MaterialPropertyBlock();
            props.SetColor("_BaseColor", color);
            renderer.SetPropertyBlock(props);
        }

        void ForgeEquipment()
        {
            var shield = Joint("Kite shield", shieldArm);
            shield.localRotation = Quaternion.Euler(-10,-62,1);
            var kite = new[]{ new Vector2(0,.38f), new Vector2(-.27f,.24f), new Vector2(-.22f,-.09f),
                new Vector2(0,-.37f), new Vector2(.22f,-.09f), new Vector2(.27f,.24f) };
            var gold = new Color(.99f,.70f,.25f);
            Plate(shield,"Brass rim",kite,Vector3.zero,.045f,gold,Vector3.one);
            Plate(shield,"Enamel",kite,Vector3.forward*.05f,.012f,new Color(.08f,.36f,.49f),Vector3.one*.82f);
            Plate(shield,"Sun boss",kite,Vector3.forward*.077f,.016f,gold,Vector3.one*.28f);
            var sword = Joint("Arming sword", swordArm);
            sword.localRotation = Quaternion.Euler(32,22,-14);
            var blade = new[]{ new Vector2(0,.83f), new Vector2(-.083f,.60f), new Vector2(-.052f,.05f),
                new Vector2(.052f,.05f), new Vector2(.083f,.60f) };
            Plate(sword,"Steel blade",blade,Vector3.zero,.027f,new Color(.77f,.93f,1f),Vector3.one);
            var bar = new[]{ new Vector2(-1,1), new Vector2(-1,-1), new Vector2(1,-1), new Vector2(1,1) };
            Plate(sword,"Crossguard",bar,Vector3.up*.04f,.035f,gold,new Vector3(.16f,.04f,1));
            Plate(sword,"Grip",bar,Vector3.down*.09f,.035f,new Color(.34f,.16f,.08f),new Vector3(.035f,.10f,1));
        }

        public void Remove()
        {
            if (rig)
            {
                rig.gameObject.SetActive(false);
                Object.Destroy(rig.gameObject);
            }
            foreach (var mesh in equipmentMeshes) if (mesh) Object.Destroy(mesh);
        }
    }
}
