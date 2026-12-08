using UnityEngine;
using UnityEngine.UI;

namespace JH.Test_UIManager
{
    internal sealed class UIFlowMeshProbe : MonoBehaviour, IMeshModifier
    {
#if !UNITY_2022_2_OR_NEWER
        private Mesh _captured;
#endif

        internal static Mesh Capture(Image image)
        {
#if UNITY_2022_2_OR_NEWER
            return image.canvasRenderer.GetMesh();
#else
            // 旧版 CanvasRenderer 无读回 API。从测试图像的最后一个网格修改阶段复制实际输出。
            var modifiers = image.GetComponents(typeof(IMeshModifier));
            var probe = modifiers.Length == 0 ? null : modifiers[modifiers.Length - 1] as UIFlowMeshProbe;
            if (!probe)
            {
                var previous = image.GetComponent<UIFlowMeshProbe>();
                if (previous) DestroyImmediate(previous);
                probe = image.gameObject.AddComponent<UIFlowMeshProbe>();
            }

            image.SetVerticesDirty();
            image.Rebuild(CanvasUpdate.PreRender);
            return probe._captured;
#endif
        }

        public void ModifyMesh(VertexHelper vertices)
        {
#if !UNITY_2022_2_OR_NEWER
            if (!_captured) _captured = new Mesh();
            vertices.FillMesh(_captured);
            _captured.RecalculateBounds();
#endif
        }

        public void ModifyMesh(Mesh mesh)
        {
#if !UNITY_2022_2_OR_NEWER
            using (var vertices = new VertexHelper(mesh))
                ModifyMesh(vertices);
#endif
        }

#if !UNITY_2022_2_OR_NEWER
        private void OnDestroy()
        {
            if (_captured) DestroyImmediate(_captured);
        }
#endif
    }
}
