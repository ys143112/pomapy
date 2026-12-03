using UnityEngine;
using UnityEngine.UI;

namespace Pomapy
{
    // Small HUD symbols stay crisp at the same canvas scale as their button labels.
    internal enum Symbol { Enter, Check, Pause, Quill, Replay, Spark, Guard, Move, Trophy }

    [AddComponentMenu("")]
    public sealed class ArenaGlyph : MaskableGraphic
    {
        internal Symbol symbol;

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var rect = GetPixelAdjustedRect();
            float scale = Mathf.Min(rect.width, rect.height) / 24f;
            Vector2 Point(float x, float y) => rect.center + new Vector2(x - 12, 12 - y) * scale;

            void Stroke(float x1, float y1, float x2, float y2, float weight = 2.4f)
            {
                Vector2 a = Point(x1, y1), b = Point(x2, y2);
                Vector2 n = Vector2.Perpendicular((b-a).normalized) * (.5f * weight * scale);
                int i = mesh.currentVertCount;
                mesh.AddVert(a+n, color, Vector2.zero);
                mesh.AddVert(b+n, color, Vector2.zero);
                mesh.AddVert(b-n, color, Vector2.zero);
                mesh.AddVert(a-n, color, Vector2.zero);
                mesh.AddTriangle(i,i+1,i+2);
                mesh.AddTriangle(i,i+2,i+3);
            }

            switch (symbol)
            {
                case Symbol.Enter:
                    Stroke(3,12,19,12); Stroke(12,5,20,12); Stroke(20,12,12,19); break;
                case Symbol.Check:
                    Stroke(3,12,9,18,3); Stroke(8,18,21,5,3); break;
                case Symbol.Pause:
                    Stroke(8,4,8,20,4); Stroke(16,4,16,20,4); break;
                case Symbol.Quill:
                    Stroke(4,20,15,9); Stroke(6,16,8,10); Stroke(8,10,16,3); Stroke(16,3,21,3);
                    Stroke(21,3,19,10); Stroke(19,10,12,16); Stroke(12,16,6,16); break;
                case Symbol.Replay:
                    Stroke(4,10,8,5); Stroke(8,5,14,4); Stroke(14,4,19,8); Stroke(19,8,20,14);
                    Stroke(20,14,16,19); Stroke(16,19,8,19); Stroke(4,4,4,11); Stroke(4,11,11,11); break;
                case Symbol.Spark:
                    Stroke(12,2,15,9); Stroke(15,9,22,12); Stroke(22,12,15,15); Stroke(15,15,12,22);
                    Stroke(12,22,9,15); Stroke(9,15,2,12); Stroke(2,12,9,9); Stroke(9,9,12,2); break;
                case Symbol.Guard:
                    Stroke(4,5,12,3); Stroke(12,3,20,5); Stroke(20,5,19,13); Stroke(19,13,12,21);
                    Stroke(12,21,5,13); Stroke(5,13,4,5); break;
                case Symbol.Move:
                    Stroke(3,8,18,8); Stroke(13,3,19,8); Stroke(19,8,13,13);
                    Stroke(21,16,6,16); Stroke(10,11,5,16); Stroke(5,16,10,21); break;
                case Symbol.Trophy:
                    Stroke(6,4,18,4); Stroke(7,4,8,12); Stroke(8,12,12,15); Stroke(12,15,16,12);
                    Stroke(16,12,17,4); Stroke(6,6,2,6); Stroke(2,6,3,10); Stroke(3,10,7,12);
                    Stroke(18,6,22,6); Stroke(22,6,21,10); Stroke(21,10,17,12);
                    Stroke(12,14,12,20); Stroke(7,21,17,21); break;
            }
        }
    }
}
