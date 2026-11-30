using System;
using UnityEngine;

namespace Pomapy
{
    [Serializable]
    public class FighterBuild
    {
        public string name = "동물";
        public SkillBuild skill;
        public int maxHp = 60, damage = 10, interval = 50;
        public float approach = 2f, retreat = 1.6f, range = 1.5f;
        public string[] allowed = { "Approach", "BasicAttack", "Retreat", "StrafeLeft", "StrafeRight", "AimedStrike" };

        public FighterBuild Copy()
        {
            var copy = (FighterBuild)MemberwiseClone();
            copy.allowed = (string[])allowed.Clone();
            return copy;
        }
    }

    [CreateAssetMenu(menuName = "Pomapy/Fighter Definition")]
    public class FighterDefinition : ScriptableObject
    {
        public string animalId;
        public GameObject prefab;
        public RuntimeAnimatorController animationOverride;
        public FighterBuild build = new FighterBuild();
    }
}
