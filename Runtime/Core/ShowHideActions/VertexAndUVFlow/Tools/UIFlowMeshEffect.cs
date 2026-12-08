using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using UnityEngine.UI;

namespace JH
{
    /// <summary>
    ///  通过UI网格连续形变实现流动收束动画。
    /// </summary>
    /// <remarks>
    ///  普通Image会在Canvas生成网格时被连续细分，并沿屏幕终点形成贝塞尔漏斗曲面。
    ///  <see cref="EffectAmount"/>接收调用方的线性进度，组件内部只应用一次平滑时间曲线。
    ///  位于<see cref="UIFlowGroupController"/>下时使用Controller唯一主路径和统一参数，
    ///  脱离Controller时继续使用自身序列化字段独立运行。
    /// </remarks>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Graphic))]
    [MovedFrom(true, sourceNamespace: "JH", sourceAssembly: "com.jh.uimanager.runtime",
        sourceClassName: "VertexUVFlow")]
    public partial class UIFlowMeshEffect : MonoBehaviour, IMeshModifier
    {
        /// <summary>
        ///  普通Image默认的横向细分段数。
        /// </summary>
        private const int DefaultHorizontalSegments =
            UIFlowMeshConfiguration.DefaultHorizontalSegments;

        /// <summary>
        ///  普通Image默认的纵向细分段数。
        /// </summary>
        private const int DefaultVerticalSegments =
            UIFlowMeshConfiguration.DefaultVerticalSegments;

        /// <summary>
        ///  网格至少保留的单轴细分段数。
        /// </summary>
        private const int MinimumGridSegments =
            UIFlowMeshConfiguration.MinimumGridSegments;

        /// <summary>
        ///  防止误配置产生过大Canvas网格的单轴上限。
        /// </summary>
        private const int MaximumGridSegments =
            UIFlowMeshConfiguration.MaximumGridSegments;

        /// <summary>
        ///  每个细分段覆盖的最小本地尺寸，避免小图标生成无意义的过密网格。
        /// </summary>
        private const float MinimumLocalUnitsPerSegment = 3f;

        /// <summary>
        ///  方向和距离计算使用的最小有效长度。
        /// </summary>
        private const float MinimumFlowDistance = 0.001f;

        /// <summary>
        ///  S曲线控制点沿起终点方向所在的标准比例。
        /// </summary>
        private const float CurveControlDistanceRatio =
            UIFlowMeshConfiguration.DefaultCurveControlDistanceRatio;

        /// <summary>
        ///  S曲线控制点垂直偏移占路径长度的安全上限。
        /// </summary>
        private const float MaximumCurveBendRatio =
            UIFlowMeshConfiguration.MaximumCurveBendRatio;

        /// <summary>
        ///  横向最多生成的细分段数。
        /// </summary>
        [SerializeField]
        [Range(MinimumGridSegments, MaximumGridSegments)]
        [Tooltip("仅在未由UIFlowGroupController管理时使用。")]
        private int horizontalSegments = DefaultHorizontalSegments;

        /// <summary>
        ///  纵向最多生成的细分段数。
        /// </summary>
        [SerializeField]
        [Range(MinimumGridSegments, MaximumGridSegments)]
        [Tooltip("仅在未由UIFlowGroupController管理时使用。")]
        private int verticalSegments = DefaultVerticalSegments;

        /// <summary>
        ///  背离终点的顶点相对前沿顶点的空间相位落后强度。
        /// </summary>
        [SerializeField, Range(0f, 0.75f)]
        [Tooltip("仅在未由UIFlowGroupController管理时使用。")]
        private float flowDelay = 0.42f;

        /// <summary>
        ///  S曲线控制点垂直偏移占起终点距离的比例。
        /// </summary>
        [SerializeField, Range(0f, MaximumCurveBendRatio)]
        [Tooltip("仅在未由UIFlowGroupController管理时使用。")]
        private float curveBend = 0.24f;

        /// <summary>
        ///  S曲线控制点垂直偏移的本地坐标上限。
        /// </summary>
        [SerializeField, Min(0f)]
        [Tooltip("仅在未由UIFlowGroupController管理时使用。")]
        private float maximumCurveBend = 140f;

        /// <summary>
        ///  横截面向终点收束时使用的幂指数。
        /// </summary>
        [SerializeField, Range(0.2f, 2f)]
        [Tooltip("仅在未由UIFlowGroupController管理时使用。")]
        private float funnelPower = 0.7f;

        /// <summary>
        ///  顶点透明度开始消失的曲线进度。
        /// </summary>
        [SerializeField, Range(0f, 0.99f)]
        [Tooltip("仅在未由UIFlowGroupController管理时使用。")]
        private float fadeStart = 0.84f;

        /// <summary>
        ///  调用方写入的线性动效进度。
        /// </summary>
        [SerializeField, Range(0f, 1f)]
        private float effectAmount;

        /// <summary>
        ///  旧版序列化数据保留的原始顶点位置。
        /// </summary>
        [SerializeField, HideInInspector]
        private Vector3[] originVerticesOS;
#if !UNITY_2022_2_OR_NEWER
        private bool captureOriginVertices;
#endif

        /// <summary>
        ///  旧版序列化数据保留的顶点距离顺序。
        /// </summary>
        [SerializeField, HideInInspector]
        private int[] distanceIndex;

        /// <summary>
        ///  曲面最终收束位置的屏幕坐标。
        /// </summary>
        [SerializeField]
        private Vector3 endScreenPoint;

        /// <summary>
        ///  当前根Canvas用于屏幕坐标转换的相机。
        /// </summary>
        [SerializeField, HideInInspector]
        private Camera uiCamera;

        /// <summary>
        ///  当前Graphic对应的CanvasRenderer。
        /// </summary>
        [SerializeField, HideInInspector]
        private CanvasRenderer render;

        /// <summary>
        ///  当前组件负责修改的Graphic。
        /// </summary>
        [SerializeField, HideInInspector]
        private Graphic graphic;

        /// <summary>
        ///  当前物体上的TMP文本组件；普通Image保持为空。
        /// </summary>
        [NonSerialized]
        private TMP_Text textTMP;

        /// <summary>
        ///  当前已经挂接渲染前事件的TMP文本，单独保存以保证取消订阅准确。
        /// </summary>
        [NonSerialized]
        private TMP_Text subscribedTMPText;

        /// <summary>
        ///  当前组件实际安装到Graphic上的共享材质资产引用。
        /// </summary>
        /// <remarks>
        ///  这里只记录共享资产所有权，不创建材质实例；用于模板变化或组件销毁时安全恢复。
        /// </remarks>
        [NonSerialized]
        private Material installedSharedFlowMaterial;

        // 材质赋值会同步触发Graphic回调；新更新或销毁必须使旧调用失效。
        /// <summary>共享材质更新的递增版本，用于识别同步回调中启动的新更新。</summary>
        [NonSerialized]
        private int materialUpdateVersion;

        /// <summary>是否已进入销毁清理，禁止回调重新登记或下发状态。</summary>
        [NonSerialized]
        private bool isDestroying;

        /// <summary>
        ///  当前组件是否正在使用上级Controller提供的统一主路径。
        /// </summary>
        [NonSerialized]
        private bool hasGroupFlowPath;

        /// <summary>
        ///  当前直接负责该组件的最近上级组控制器。
        /// </summary>
        [NonSerialized]
        private UIFlowGroupController groupController;

        /// <summary>
        ///  上级Controller在屏幕空间中创建且由全部子物体共享的主路径。
        /// </summary>
        [NonSerialized]
        private UIFlowPath2D groupFlowPathScreen;

        /// <summary>
        ///  上级Controller传入并由全部子物体共同使用的不可变网格参数。
        /// </summary>
        [NonSerialized]
        private UIFlowMeshConfiguration groupConfiguration;

        /// <summary>
        ///  缓存Graphic本轮生成的未变形顶点，避免细分和形变阶段重复读取。
        /// </summary>
        private readonly List<UIVertex> sourceVertices =
            new List<UIVertex>(DefaultHorizontalSegments * DefaultVerticalSegments);

        /// <summary>
        ///  可以由多个Graphic共同使用的流动材质模板。
        /// </summary>
        /// <remarks>
        ///  继续保留原有字段名，兼容已有Prefab和<see cref="UIFlowGroupController"/>赋值；
        ///  只有Graphic使用defaultMaterial时才会安装该共享资产，自定义材质始终优先保留。
        /// </remarks>
        public Material materialPrefab;

        /// <summary>
        ///  更新可选共享流动材质，并在运行时重新核对当前Graphic的材质所有权。
        /// </summary>
        /// <param name="sharedMaterial">默认Graphic可以共同使用的流动材质；为空时使用CPU降级路径。</param>
        internal void ApplySharedMaterial(Material sharedMaterial)
        {
            // 销毁开始后不再更新模板或访问 Graphic。
            if (isDestroying || !this) return;
            // 为本轮材质替换分配版本，识别同步回调中启动的新更新。
            var updateVersion = ++materialUpdateVersion;
            // 先保存本轮模板，后续初始化与 Shader 能力判断读取同一配置。
            materialPrefab = sharedMaterial;

            // 仅处理本组件主动安装的旧共享材质，用户后来替换的自定义材质绝不能恢复。
            if (installedSharedFlowMaterial && installedSharedFlowMaterial != sharedMaterial)
            {
                // 暂存本组件此前安装的共享材质，供精确比较与恢复。
                var previousMaterial = installedSharedFlowMaterial;
                // 先撤销旧安装关系，清理回调中的新更新才能独立登记自己的材质。
                installedSharedFlowMaterial = null;

                // 当前材质仍是旧模板时恢复defaultMaterial，避免旧共享材质残留在Graphic上。
                if (graphic && graphic.material == previousMaterial)
                {
                    // setter同时触发材质标脏；回调可能换组、重入更新或销毁本组件。
                    graphic.material = null;
                    // 清理回调已换组或销毁组件时终止旧替换流程。
                    if (!IsCurrentMaterialUpdate(updateVersion)) return;
                }
            }

            // 编辑器只保存模板并刷新预览网格，禁止把运行时共享材质写入Prefab的Graphic字段。
            if (!Application.isPlaying)
            {
                // 新模板可能改变Shader淡出路径，下一次Canvas更新必须重新生成顶点。
                MarkVerticesDirty();

                // 编辑器配置阶段不执行任何运行时材质替换。
                return;
            }

            // 兼容父控制器Awake早于或晚于子组件Awake的两种不确定执行顺序。
            InitializeReferences();

            // 按Graphic当前材质重新选择自定义材质保留或共享材质安装路径。
            InitializeSharedFlowMaterial(updateVersion);
            // 安装回调已启动新更新时不再发送旧调用的网格刷新。
            if (!IsCurrentMaterialUpdate(updateVersion)) return;

            // 材质能力变化后立即重新生成顶点进度或顶点Alpha路径。
            MarkVerticesDirty();
        }

        /// <summary>判断材质调用是否仍属于存活组件的最新更新。</summary>
        /// <param name="updateVersion">本次材质调用开始时捕获的更新版本。</param>
        /// <returns>组件仍存活且尚无更新调用取代本次调用时为真。</returns>
        private bool IsCurrentMaterialUpdate(int updateVersion)
        {
            // 仅存活组件的最新版本可以继续修改材质相关状态。
            return !isDestroying && this && materialUpdateVersion == updateVersion;
        }

        /// <summary>
        ///  使用上级Controller提供的统一屏幕路径、网格参数和当前线性进度。
        /// </summary>
        /// <param name="controller">本次下发组状态的唯一直属Controller。</param>
        /// <param name="screenPath">全部同组子物体共同采样的屏幕空间主路径。</param>
        /// <param name="configuration">全部同组子物体共同使用的不可变网格参数。</param>
        /// <param name="linearProgress">已经包含当前子物体时间错峰的零到一线性进度。</param>
        internal void ApplyGroupFlow(
            UIFlowGroupController controller,
            in UIFlowPath2D screenPath,
            in UIFlowMeshConfiguration configuration,
            float linearProgress)
        {
            // Controller已经在消费前核对实际父级，先登记当前唯一组状态所有者。
            groupController = controller;

            // 记录当前由Controller负责，网格重建时禁止再次从自身字段派生另一条曲线。
            hasGroupFlowPath = true;

            // 保存统一屏幕路径，避免不同RectTransform坐标空间重新计算出不同法线。
            groupFlowPathScreen = screenPath;

            // 保存同组唯一配置，子物体自身序列化参数仅作为脱离Controller时的降级值。
            groupConfiguration = configuration;

            // 统一路径终点同时作为单组件公开终点，外部检查仍能读取准确目标。
            endScreenPoint = screenPath.End;

            // 子物体保留可选时间错峰，但空间路径和形变参数始终来自同一Controller。
            effectAmount = Mathf.Clamp01(linearProgress);

            // 路径、参数和进度一次写完后只触发一次Canvas网格重建。
            MarkVerticesDirty();
        }

        /// <summary>
        ///  坐标转换失败时登记当前Controller并应用独立路径降级状态。
        /// </summary>
        /// <param name="controller">本次下发降级状态的唯一直属Controller。</param>
        /// <param name="screenEndPoint">当前Controller提供的屏幕空间终点。</param>
        /// <param name="linearProgress">已经包含当前子物体时间错峰的零到一线性进度。</param>
        internal void ApplyGroupFallback(
            UIFlowGroupController controller,
            Vector3 screenEndPoint,
            float linearProgress)
        {
            // 即使统一路径暂时无法建立，离组清理仍必须知道当前唯一状态所有者。
            groupController = controller;

            // 清除统一路径标记，下一帧重新从当前Graphic中心创建本地路径。
            hasGroupFlowPath = false;

            // 释放已失效的屏幕路径值，避免调试器显示已经不再使用的旧控制点。
            groupFlowPathScreen = default;

            // 清空旧Controller参数，独立模式只读取组件自身序列化字段。
            groupConfiguration = default;

            // 降级路径仍使用Controller终点，Canvas恢复后不会出现目标点跳变。
            endScreenPoint = screenEndPoint;

            // 降级模式保留相同时间错峰，不让异常Canvas导致动画节奏突变。
            effectAmount = Mathf.Clamp01(linearProgress);

            // 归属、路径、终点和进度全部写完后只请求一次Canvas网格重建。
            MarkVerticesDirty();
        }

        /// <summary>
        ///  解除指定Controller归属并恢复完全可见的独立网格状态。
        /// </summary>
        /// <param name="controller">请求释放当前组件的旧Controller。</param>
        internal void DetachGroupController(UIFlowGroupController controller)
        {
            // 迟到旧Controller不能清除后来Controller已经建立的归属。
            if (groupController != controller) return;

            // 先清空唯一归属，迟到的旧Controller随后不能再次通过所有权检查。
            groupController = null;

            // 旧组路径和配置不能继续参与离组后的网格重建。
            hasGroupFlowPath = false;
            // 清除已不属于当前成员的组路径快照。
            groupFlowPathScreen = default;
            // 清除旧组参数，使独立模式重新读取自身配置。
            groupConfiguration = default;

            // 离开旧面板的Graphic必须完整显示，不能继承隐藏动画的中间帧或末帧。
            effectAmount = 0f;

            // 路径和进度同时恢复后只请求一次Canvas网格重建。
            MarkVerticesDirty();
        }

        /// <summary>
        ///  获取当前Graphic原始矩形中心对应的世界坐标。
        /// </summary>
        /// <returns>可用于Controller计算整个子物体组中心的世界坐标。</returns>
        internal Vector3 GetSourceCenterWorldPoint()
        {
            // UI流动组件由RequireComponent保证位于RectTransform节点，异常节点使用Transform位置降级。
            if (!(transform is RectTransform rectTransform)) return transform.position;

            // 使用Rect中心而不是Pivot，非中心Pivot的子物体也能得到正确的视觉中心。
            return rectTransform.TransformPoint(rectTransform.rect.center);
        }

        /// <summary>
        ///  获取或设置曲面最终收束位置的屏幕坐标。
        /// </summary>
        public Vector3 EndScreenPoint
        {
            get => endScreenPoint;
            set
            {
                // 保存屏幕像素终点，Overlay和Camera Canvas都统一从该空间开始转换。
                endScreenPoint = value;

                // 终点变化会改变全部顶点的路径和漏斗朝向。
                MarkVerticesDirty();

                // 继续维护旧版距离数据，保证现有序列化与外部检查逻辑不失效。
                UpdateDistanceIndexFromCachedVertices();
            }
        }

        /// <summary>
        ///  获取或设置零到一之间的线性动效进度。
        /// </summary>
        /// <remarks>
        ///  调用方应使用线性Tween；组件会把该值通过一次SmoothStep转换为最终曲线进度。
        /// </remarks>
        public float EffectAmount
        {
            get => effectAmount;
            set
            {
                // 对异常调用做边界保护，序列化字段始终保持标准化线性语义。
                effectAmount = Mathf.Clamp01(value);

                // 交给Graphic标准重建流程，避免直接SetMesh破坏Mask或被下一次重建覆盖。
                MarkVerticesDirty();
            }
        }

        /// <summary>
        ///  使用当前组件序列化的弯曲参数创建一条可逆二维S曲线。
        /// </summary>
        /// <param name="startPoint">调用方坐标空间中的路径起点。</param>
        /// <param name="targetPoint">与起点处于同一坐标空间的路径终点。</param>
        /// <returns>旧漏斗网格、刚性主体和Ribbon可以共同采样的不可变路径。</returns>
        public UIFlowPath2D CreatePath(
            Vector2 startPoint,
            Vector2 targetPoint)
        {
            // 公开独立路径始终使用组件自身参数，不泄漏只在当前Controller层级有效的临时状态。
            var configuration = CreateStandaloneConfiguration();

            // 曲线数学集中在UIFlowPath2D，禁止不同表现层各自维护另一套控制点公式。
            return UIFlowPath2D.CreateReversibleS(
                startPoint,
                targetPoint,
                configuration.CurveControlDistanceRatio,
                configuration.CurveBend,
                configuration.MaximumCurveBend,
                MaximumCurveBendRatio);
        }

        /// <summary>
        ///  从当前组件的序列化降级字段创建一份经过边界保护的不可变配置。
        /// </summary>
        /// <returns>脱离Controller时供当前Graphic独立使用的网格形变参数。</returns>
        private UIFlowMeshConfiguration CreateStandaloneConfiguration()
        {
            // 独立组件没有组队形偏移，收束指数仍使用中性值保证配置结构完整。
            const float standaloneFormationCollapsePower = 1f;

            // 构造函数统一执行运行时边界保护，外部脚本写入异常序列化值也不会污染网格。
            return new UIFlowMeshConfiguration(
                horizontalSegments,
                verticalSegments,
                flowDelay,
                CurveControlDistanceRatio,
                curveBend,
                maximumCurveBend,
                funnelPower,
                fadeStart,
                standaloneFormationCollapsePower);
        }

        /// <summary>初始化渲染引用、共享材质和 TMP 订阅并请求首帧网格。</summary>
        private void Awake()
        {
            // 运行时动态创建和旧Prefab都从同一入口补全必要引用。
            InitializeReferences();

            // 仅在Graphic没有自定义材质时安装共享流动材质，保留原有特殊Shader效果。
            InitializeSharedFlowMaterial(++materialUpdateVersion);
            // 初始化材质期间的回调若已销毁组件，不继续订阅或标脏。
            if (isDestroying || !this) return;

            // Unity 6的TMP不经过Graphic网格修改器，必须使用其正式渲染前事件修改全部材质网格。
            SubscribeTMPPreRenderText();

            // 首帧由Graphic重新生成一次连续网格。
            MarkVerticesDirty();
        }

        /// <summary>启用时恢复渲染引用与订阅，并同步最近流动组状态。</summary>
        private void OnEnable()
        {
            // 组件重新启用或池化图标激活时重新解析可能变化的Canvas层级。
            InitializeReferences();

            // 池化TMP重新启用后恢复唯一一次渲染前订阅。
            SubscribeTMPPreRenderText();

            // 深层新增不会通知Controller根节点，成员必须在首次网格重建前主动同步组状态。
            SynchronizeGroupController();

            // 重新启用后必须让Graphic抛弃上一次动效末帧。
            MarkVerticesDirty();
        }

        /// <summary>停用时解除 TMP 订阅并请求恢复未变形网格。</summary>
        private void OnDisable()
        {
            // 停用期间不允许TMP事件继续修改其他系统触发的文字重建结果。
            UnsubscribeTMPPreRenderText();

            // TMP还需要属性变化标记，才能在下一次Canvas重建时恢复未变形的文字网格。
            MarkVerticesDirty();
        }

        /// <summary>撤销材质更新和 TMP 订阅，只恢复本组件仍持有的共享材质。</summary>
        private void OnDestroy()
        {
            // 先阻止重入更新，避免清理回调重新安装材质。
            isDestroying = true;
            // 使所有尚未返回的旧材质更新版本失效。
            ++materialUpdateVersion;
            // 暂存拥有的共享材质，用于仅恢复本组件仍持有的材质槽。
            var previousMaterial = installedSharedFlowMaterial;
            // 恢复材质也会触发回调；销毁期间不允许迟到调用重新登记所有权。
            installedSharedFlowMaterial = null;

            // 销毁前无条件解除TMP事件，禁止委托持有已经销毁的UIFlowMeshEffect实例。
            UnsubscribeTMPPreRenderText();

            // 只有本组件主动安装且仍未被外部替换的共享材质才恢复为Graphic默认材质。
            if (graphic && previousMaterial && graphic.material == previousMaterial)
            {
                // setter会标脏；回调返回后不再访问Graphic或改写安装记录。
                graphic.material = null;
            }
        }

        /// <summary>Canvas 层级变化后刷新相机、流动组与网格。</summary>
        private void OnCanvasHierarchyChanged()
        {
            // 工具影子运行时会换到嵌套排序Canvas，必须按新的rootCanvas重新取相机。
            RefreshUICamera();

            // Canvas 层级变化后重新核对最近的组控制器。
            SynchronizeGroupController();

            // 新Canvas拥有独立的Graphic重建时机，立即标脏以提交正确坐标曲面。
            MarkVerticesDirty();
        }

        /// <summary>换父后重新解析渲染上下文并同步流动组归属。</summary>
        private void OnTransformParentChanged()
        {
            // 换父后Graphic引用不变，但Canvas和相机语义可能已经完全不同。
            InitializeReferences();

            // 换父后释放旧组并登记新组的当前状态。
            SynchronizeGroupController();

            // 新父节点下重新生成屏幕终点对应的本地网格。
            MarkVerticesDirty();
        }

        /// <summary>释放旧流动组状态，并向最近且可接收成员的控制器登记。</summary>
        private void SynchronizeGroupController()
        {
            // 销毁清理期间不查询层级或重新登记组状态。
            if (isDestroying || !this) return;
            // GetComponentInParent包含自身，Controller与Graphic位于同一节点时也能登记。
            var currentController = UIFlowGroupController.FindNearest(this);
            // 最近控制器发生变化时先解除仍登记的旧组。
            if (groupController && groupController != currentController)
                // 恢复独立可见状态并清除旧路径与参数。
                DetachGroupController(groupController);
            // 释放旧组的同步标脏回调可能销毁本组件，再次检查后才登记。
            if (isDestroying || !this) return;
            // 停用的效果保留Graphic原貌；对象或组件重新启用时再取得当时的组状态。
            if (isActiveAndEnabled && currentController)
                // 向最近控制器请求登记，由控制器核对启用状态与实际归属。
                currentController.RegisterFlowMeshEffect(this);
        }

        /// <summary>限制编辑器配置范围并刷新引用与网格预览。</summary>
        private void OnValidate()
        {
            // 编辑器输入统一限制在实现可承受的网格范围内。
            horizontalSegments = Mathf.Clamp(
                horizontalSegments, MinimumGridSegments, MaximumGridSegments);
            // 把纵向细分段数限制在统一网格配置的安全范围内。
            verticalSegments = Mathf.Clamp(
                verticalSegments, MinimumGridSegments, MaximumGridSegments);
            // 限制空间相位差，避免后沿顶点过度滞后。
            flowDelay = Mathf.Clamp(flowDelay, 0f, 0.75f);
            // 限制弯曲比例，保持可逆 S 曲线的稳定形状。
            curveBend = Mathf.Clamp(curveBend, 0f, MaximumCurveBendRatio);
            // 弯曲绝对上限不能为负。
            maximumCurveBend = Mathf.Max(0f, maximumCurveBend);
            // 将横向漏斗收束指数限制为有效范围。
            funnelPower = Mathf.Clamp(funnelPower, 0.2f, 2f);
            // 淡出起点必须早于终点，保证尾段存在有效区间。
            fadeStart = Mathf.Clamp(fadeStart, 0f, 0.99f);
            // 编辑器中的隐藏进度同样限制为零到一。
            effectAmount = Mathf.Clamp01(effectAmount);

            // Prefab编辑阶段允许没有Canvas，引用入口会按Overlay语义安全降级。
            InitializeReferences();

            // 编辑器校验只刷新网格，不把运行时共享材质写入Graphic序列化字段。
            MarkVerticesDirty();
        }

        /// <summary>
        ///  使用兼容旧Unity版本的Mesh入口修改Graphic网格。
        /// </summary>
        /// <param name="mesh">Graphic生成并等待修改的网格。</param>
        public void ModifyMesh(Mesh mesh)
        {
            // 空网格没有可供细分或形变的数据。
            if (!mesh) return;

            // VertexHelper保证位置、UV、颜色和索引通道按UGUI格式一起读写。
            using (var vertexHelper = new VertexHelper(mesh))
            {
                // 两个IMeshModifier入口复用完全相同的连续曲面逻辑。
                ModifyMesh(vertexHelper);

                // 将修改后的全部顶点通道和拓扑写回Graphic提供的Mesh。
                vertexHelper.FillMesh(mesh);
            }
        }

        /// <summary>
        ///  将Graphic原始网格修改为连续的贝塞尔漏斗曲面。
        /// </summary>
        /// <param name="vertexHelper">Graphic本帧重新生成的可靠源网格。</param>
        public void ModifyMesh(VertexHelper vertexHelper)
        {
            ModifyGraphicMesh(vertexHelper);
#if !UNITY_2022_2_OR_NEWER
            if (captureOriginVertices && vertexHelper != null)
            {
                originVerticesOS = new Vector3[vertexHelper.currentVertCount];
                var vertex = default(UIVertex);
                for (var i = 0; i < originVerticesOS.Length; i++)
                {
                    vertexHelper.PopulateUIVertex(ref vertex, i);
                    originVerticesOS[i] = vertex.position;
                }
            }
#endif
        }

        private void ModifyGraphicMesh(VertexHelper vertexHelper)
        {
            // 停用状态必须保留Graphic自身网格，保证组件开关和遮罩重建稳定。
            if (!isActiveAndEnabled || vertexHelper == null || vertexHelper.currentVertCount == 0)
                // 停用、空网格或无顶点时保留 Graphic 本帧原始结果。
                return;

            // 动态AddComponent或反序列化恢复时允许网格回调早于常规引用缓存。
            if (!graphic) InitializeReferences();

            // Unity 6的TMP由OnPreRenderText专用路径处理，禁止未来版本意外重复形变。
            if (graphic is TMP_Text) return;

            // 零进度直接保留Graphic原始网格，避免静止UI承担额外顶点成本。
            if (effectAmount <= 0f) return;

            // 每次都从Graphic当帧提供的未变形网格开始，禁止在旧形变结果上累计误差。
            CacheSourceVertices(vertexHelper);
            // 没有缓存到源顶点时结束本次形变。
            if (sourceVertices.Count == 0) return;

            // 标准Simple Image的四顶点可以安全重建为高细分连续曲面。
            if (CanBuildSubdividedImageGrid())
            {
                // 重建标准 Image 的高细分连续网格并应用流动形变。
                BuildSubdividedImageGrid(vertexHelper);
                // 已完成细分网格后不再重复修改旧拓扑。
                return;
            }

            // TMP、Filled/Sliced Image和自定义Graphic保留原拓扑，但全部已有顶点仍参与流动。
            DeformExistingVertices(vertexHelper);
        }

        /// <summary>
        ///  订阅当前TMP文本的正式渲染前网格事件。
        /// </summary>
        /// <remarks>
        ///  Unity 6的TextMeshProUGUI直接上传自身meshInfo，不会进入Graphic的IMeshModifier流程。
        /// </remarks>
        private void SubscribeTMPPreRenderText()
        {
            // 动态组件和反序列化恢复都重新取得当前物体上的TMP引用。
            var currentTMPText = textTMP ? textTMP : GetComponent<TMP_Text>();

            // 已经订阅同一个TMP实例时直接复用，防止Awake和OnEnable造成重复回调。
            if (currentTMPText == subscribedTMPText) return;

            // TMP组件被替换时先从旧实例移除委托，再处理新实例。
            UnsubscribeTMPPreRenderText();
            // 保存当前 TMP 引用供网格与材质路径判定。
            textTMP = currentTMPText;

            // 普通Image和停用组件不需要持有任何TMP事件。
            if (!isActiveAndEnabled || !textTMP) return;

            // 先移除一次同名委托可以兼容脚本重载后遗留的重复订阅状态。
            textTMP.OnPreRenderText -= HandleTMPPreRenderText;

            // 在TMP把主网格和全部子材质网格上传CanvasRenderer之前修改顶点数组。
            textTMP.OnPreRenderText += HandleTMPPreRenderText;
            // 记录实际订阅对象，避免重复绑定或解绑错误文本。
            subscribedTMPText = textTMP;
        }

        /// <summary>
        ///  解除当前UIFlowMeshEffect持有的TMP渲染前事件。
        /// </summary>
        private void UnsubscribeTMPPreRenderText()
        {
            // 先清空字段所有权，事件移除期间发生的生命周期回调不会再次命中旧实例。
            var previousTMPText = subscribedTMPText;
            // 清除订阅记录，下一次启用可以重新绑定当前文本。
            subscribedTMPText = null;

            // TMP已经随GameObject销毁时事件本身也会释放，无需访问失效原生对象。
            if (!previousTMPText) return;

            // 精确移除本组件的方法，其他TMP效果订阅者保持不变。
            previousTMPText.OnPreRenderText -= HandleTMPPreRenderText;
        }

        /// <summary>
        ///  在TMP上传网格前让全部材质和全部字形顶点参与同一贝塞尔漏斗形变。
        /// </summary>
        /// <param name="textInfo">TMP本轮刚生成、尚未上传到CanvasRenderer的完整文本网格信息。</param>
        private void HandleTMPPreRenderText(TMP_TextInfo textInfo)
        {
            // 停用、销毁过渡和零进度都必须原样保留TMP刚生成的SDF网格。
            if (!isActiveAndEnabled || effectAmount <= 0f || textInfo == null) return;

            // 没有材质网格时不存在可以计算边界或修改的文字顶点。
            var meshInfos = textInfo.meshInfo;
            // 文本没有材质网格时不执行边界与顶点遍历。
            if (meshInfos == null || meshInfos.Length == 0) return;

            // 只处理TMP本轮声明为有效的材质数量，忽略容量数组中的历史网格。
            var materialCount = Mathf.Clamp(textInfo.materialCount, 0, meshInfos.Length);
            // 没有有效材质区间时无需生成形变上下文。
            if (materialCount == 0) return;

            // 所有材质必须先共同计算一次整体边界，主文字和Fallback/Sprite子网格才能流向同一中心。
            if (!TryCalculateTMPBounds(meshInfos, materialCount, out var sourceBounds)) return;

            // 复用Image与复杂Graphic完全相同的屏幕终点、时间曲线和贝塞尔漏斗上下文。
            var flowContext = CreateFlowContext(sourceBounds);

            // 逐材质处理TMP随后会上传的真实顶点数组，包含主字体、Fallback字体和Sprite网格。
            for (var materialIndex = 0; materialIndex < materialCount; materialIndex++)
            {
                // 取得当前材质对应的 TMP 顶点与颜色缓冲区。
                var meshInfo = meshInfos[materialIndex];
                // 限制到当前实际有效的顶点数，忽略 TMP 复用缓冲区的尾部。
                var validVertexCount = GetValidTMPVertexCount(meshInfo);
                // 空子网格不参与本帧形变。
                if (validVertexCount == 0) continue;

                // TMP_MeshInfo是结构体，但顶点和颜色字段均为引用数组，原地修改会保留到上传阶段。
                var vertices = meshInfo.vertices;
                // 取得与顶点对应的颜色缓冲区，保留原文字颜色。
                var colors = meshInfo.colors32;
                // 仅修改当前子网格中的有效顶点。
                for (var vertexIndex = 0; vertexIndex < validVertexCount; vertexIndex++)
                {
                    // 每个字形四角和每个材质子网格都复用现有连续曲面位置公式。
                    vertices[vertexIndex] = DeformPosition(vertices[vertexIndex], flowContext);

                    // 标准TMP SDF材质没有流体Shader进度时，通过现有顶点Alpha完成尾段柔和消失。
                    if (colors != null && vertexIndex < colors.Length)
                        // 按统一尾段曲线降低文字顶点 Alpha，保留各字原始颜色。
                        colors[vertexIndex] = ApplyFade(
                            colors[vertexIndex],
                            flowContext.Progress,
                            flowContext.UseVertexFade,
                            flowContext.Configuration.FadeStart);
                }
            }
        }

        /// <summary>
        ///  使用全部有效TMP材质顶点计算统一的本地二维边界。
        /// </summary>
        /// <param name="meshInfos">TMP本轮生成的材质网格数组。</param>
        /// <param name="materialCount">数组中本轮有效的材质数量。</param>
        /// <param name="bounds">成功时返回全部字形共同占用的本地边界。</param>
        /// <returns>至少存在一个有效顶点时返回true。</returns>
        private static bool TryCalculateTMPBounds(
            TMP_MeshInfo[] meshInfos,
            int materialCount,
            out Rect bounds)
        {
            // 默认空边界只用于失败返回，成功路径会由第一个有效顶点初始化。
            bounds = default;
            // 记录是否已经遇到首个有效顶点。
            var hasVertex = false;
            // 初始化边界下界，首个顶点到来时再赋实际位置。
            var minimum = Vector2.zero;
            // 初始化边界上界，避免沿用上一帧范围。
            var maximum = Vector2.zero;

            // 边界必须跨越全部材质，否则Fallback字形会围绕另一中心产生跳裂。
            for (var materialIndex = 0; materialIndex < materialCount; materialIndex++)
            {
                // 取得当前材质的 TMP 网格信息。
                var meshInfo = meshInfos[materialIndex];
                // 只遍历网格当前声明且缓冲区能够容纳的顶点。
                var validVertexCount = GetValidTMPVertexCount(meshInfo);
                // 累积当前子网格的全部有效顶点边界。
                for (var vertexIndex = 0; vertexIndex < validVertexCount; vertexIndex++)
                {
                    // 读取文本顶点的本地三维位置。
                    var vertex = meshInfo.vertices[vertexIndex];
                    // 边界只需要 UI 平面的二维坐标。
                    var position = new Vector2(vertex.x, vertex.y);

                    // 第一个真实顶点负责初始化最小值和最大值，禁止零点把偏移文字边界错误扩大。
                    if (!hasVertex)
                    {
                        // 首个有效顶点同时确定边界下界。
                        minimum = position;
                        // 首个有效顶点同时确定边界上界。
                        maximum = position;
                        // 标记边界已建立，后续顶点进入扩展路径。
                        hasVertex = true;
                        // 首顶点已完成初始化，不重复执行边界扩展。
                        continue;
                    }

                    // 按坐标分量扩展边界最小值。
                    minimum = Vector2.Min(minimum, position);
                    // 按坐标分量扩展边界最大值。
                    maximum = Vector2.Max(maximum, position);
                }
            }

            // 空文本和全部材质零顶点时保持TMP原始空网格。
            if (!hasVertex) return false;

            // 用最小点与跨度构建覆盖所有文字子网格的矩形。
            bounds = new Rect(minimum, maximum - minimum);
            // 已经取得至少一个有效顶点，边界计算成功。
            return true;
        }

        /// <summary>
        ///  取得单个TMP材质网格中本轮可以安全访问的有效顶点数。
        /// </summary>
        /// <param name="meshInfo">需要检查的TMP材质网格。</param>
        /// <returns>同时受vertexCount和顶点数组容量约束的非负数量。</returns>
        private static int GetValidTMPVertexCount(TMP_MeshInfo meshInfo)
        {
            // 未分配顶点数组的材质槽位属于TMP容量占位，不参与边界和形变。
            if (meshInfo.vertices == null) return 0;

            // 防御异常第三方TMP扩展写入越界vertexCount，禁止影响整个Canvas重建。
            return Mathf.Clamp(meshInfo.vertexCount, 0, meshInfo.vertices.Length);
        }

        /// <summary>
        ///  请求Graphic提交当前原始网格，并维护旧版公开调用需要的顶点缓存。
        /// </summary>
        public void UpdateOriginVertices()
        {
            // 运行时动态创建组件时补全OnValidate通常负责保存的引用。
            if (!graphic || !render) InitializeReferences();

            // 缺少必要图形组件时没有可以记录的UI网格。
            if (!graphic || !render) return;

            // 请求标准Graphic流程生成当前Sprite或文字对应的可靠源网格。
#if UNITY_2022_2_OR_NEWER
            graphic.SetVerticesDirty();

            // 当前调用由旧API约定需要立即取得结果，因此主动提交一次Canvas重建。
            Canvas.ForceUpdateCanvases();

            // CanvasRenderer保存Graphic最终提交的网格，空结果在下一帧可自然重试。
            var mesh = render.GetMesh();
            // CanvasRenderer 尚未提供网格时保留现有兼容缓存。
            if (!mesh) return;

            // 复制顶点只用于兼容旧序列化和距离排序，不参与逐帧曲面生成。
            originVerticesOS = mesh.vertices;
#else
            // 旧版 CanvasRenderer 无法读回网格，在 uGUI 重建时记录同一批顶点。
            var wasCapturing = captureOriginVertices;
            captureOriginVertices = true;
            try
            {
                MarkVerticesDirty();
                Canvas.ForceUpdateCanvases();
                if (textTMP && textTMP.mesh) originVerticesOS = textTMP.mesh.vertices;
            }
            finally
            {
                captureOriginVertices = wasCapturing;
            }
#endif

            // 原始顶点更新后同步维护旧距离顺序。
            UpdateDistanceIndexFromCachedVertices();
        }

        /// <summary>
        ///  缓存Graphic当前未变形网格的全部顶点通道。
        /// </summary>
        /// <param name="vertexHelper">Graphic生成的源网格。</param>
        private void CacheSourceVertices(VertexHelper vertexHelper)
        {
            // List只清除逻辑长度，容量会在后续动画帧复用。
            sourceVertices.Clear();

            // UIVertex同时保存Sprite UV、颜色、法线和切线，细分时必须完整保留。
            for (var index = 0; index < vertexHelper.currentVertCount; index++)
            {
                // 准备承接 VertexHelper 完整顶点通道的结构体。
                var vertex = default(UIVertex);
                // 读取当前索引的原始 UI 顶点。
                vertexHelper.PopulateUIVertex(ref vertex, index);
                // 保存副本，后续形变始终基于当帧未变形数据。
                sourceVertices.Add(vertex);
            }
        }

        /// <summary>
        ///  判断当前Graphic是否可以按标准四角Image生成规则细分。
        /// </summary>
        /// <returns>可以安全重建四边形拓扑时返回true。</returns>
        private bool CanBuildSubdividedImageGrid()
        {
            // TMP和自定义Graphic必须保留自身字形或业务拓扑。
            if (!(graphic is Image image)) return false;

            // Sliced、Tiled和Filled Image拥有额外语义，不能替换成普通矩形网格。
            if (image.type != Image.Type.Simple) return false;

            // Sprite自带的四顶点也可能是菱形等非矩形，显式Sprite Mesh必须保留原拓扑。
            if (image.useSpriteMesh) return false;

            // 只有标准四角源网格可以通过双线性插值得到无缝Sprite UV。
            return sourceVertices.Count == 4;
        }

        /// <summary>
        ///  将标准Image四边形重建为高细分连续网格并应用漏斗曲面。
        /// </summary>
        /// <param name="vertexHelper">等待替换拓扑的Graphic网格。</param>
        private void BuildSubdividedImageGrid(VertexHelper vertexHelper)
        {
            // 从真实源顶点而非RectTransform推导边界，完整支持preserveAspect和Sprite裁边。
            var sourceBounds = CalculateBounds(sourceVertices);
            // 任一方向没有有效尺寸时无法建立二维细分网格。
            if (sourceBounds.width <= Mathf.Epsilon || sourceBounds.height <= Mathf.Epsilon) return;

            // 按空间角点查找源顶点，避免依赖Unity版本可能变化的四顶点排列顺序。
            var bottomLeft = FindClosestVertex(new Vector2(sourceBounds.xMin, sourceBounds.yMin));
            // 匹配左上角的原始顶点，保留该角的颜色与 UV 等通道。
            var topLeft = FindClosestVertex(new Vector2(sourceBounds.xMin, sourceBounds.yMax));
            // 匹配右上角原始顶点。
            var topRight = FindClosestVertex(new Vector2(sourceBounds.xMax, sourceBounds.yMax));
            // 匹配右下角原始顶点。
            var bottomRight = FindClosestVertex(new Vector2(sourceBounds.xMax, sourceBounds.yMin));

            // 小图标按本地尺寸自动减少细分，大图标最多使用24×16默认上限。
            // Controller模式读取统一配置，独立组件继续使用自身序列化降级参数。
            var configuration = ResolveConfiguration();

            // 横向细分由当前有效配置和Graphic实际尺寸共同限制。
            var resolvedHorizontalSegments = ResolveSegmentCount(
                configuration.HorizontalSegments,
                sourceBounds.width);

            // 纵向细分使用同一份有效配置，所有同组子物体保持一致的质量等级。
            var resolvedVerticalSegments = ResolveSegmentCount(
                configuration.VerticalSegments,
                sourceBounds.height);

            // 同一帧全部顶点共享路径上下文，避免逐顶点重复做Canvas和贝塞尔准备计算。
            var flowContext = CreateFlowContext(sourceBounds);

            // 清除原四边形，随后一次性写入连续网格和规则索引。
            vertexHelper.Clear();

            // 先生成全部网格顶点，UV和颜色通过四角双线性插值保持连续。
            for (var y = 0; y <= resolvedVerticalSegments; y++)
            {
                // 将当前行映射为零到一的纵向插值比例。
                var verticalRatio = y / (float)resolvedVerticalSegments;
                // 逐列生成当前行的细分顶点，并包含最右边界。
                for (var x = 0; x <= resolvedHorizontalSegments; x++)
                {
                    // 将当前列映射为零到一的横向插值比例。
                    var horizontalRatio = x / (float)resolvedHorizontalSegments;
                    // 对原始四角全部通道进行双线性插值，得到当前网格点。
                    var vertex = BilinearInterpolate(
                        bottomLeft,
                        topLeft,
                        topRight,
                        bottomRight,
                        horizontalRatio,
                        verticalRatio);

                    // 每个细分顶点都沿同一屏幕终点方向参与贝塞尔漏斗形变。
                    vertex.position = DeformPosition(vertex.position, flowContext);

                    // 只有共享流动Shader需要从uv0.z读取当前Graphic自己的独立进度。
                    vertex = ApplySharedShaderProgress(vertex, flowContext);

                    // 尾段使用顶点Alpha柔和收口，避免终点残留一个高亮像素。
                    vertex.color = ApplyFade(
                        vertex.color,
                        flowContext.Progress,
                        flowContext.UseVertexFade,
                        flowContext.Configuration.FadeStart);
                    // 将形变与透明度处理后的顶点加入输出网格。
                    vertexHelper.AddVert(vertex);
                }
            }

            // 规则网格每个单元使用相同绕序的两个三角形，避免出现裂缝或棋盘翻面。
            var verticesPerRow = resolvedHorizontalSegments + 1;
            // 逐行连接相邻细分站点，最后一行只作为上边界。
            for (var y = 0; y < resolvedVerticalSegments; y++)
            {
                // 逐列把一个矩形单元拆为两个三角形。
                for (var x = 0; x < resolvedHorizontalSegments; x++)
                {
                    // 计算当前网格单元的左下角索引。
                    var bottomLeftIndex = y * verticesPerRow + x;
                    // 右下角紧邻当前行左下角。
                    var bottomRightIndex = bottomLeftIndex + 1;
                    // 左上角位于下一行相同列。
                    var topLeftIndex = bottomLeftIndex + verticesPerRow;
                    // 右上角紧邻下一行左上角。
                    var topRightIndex = topLeftIndex + 1;

                    // 添加单元左下、左上、右上组成的第一个三角形。
                    vertexHelper.AddTriangle(bottomLeftIndex, topLeftIndex, topRightIndex);
                    // 添加单元左下、右上、右下组成的第二个三角形。
                    vertexHelper.AddTriangle(bottomLeftIndex, topRightIndex, bottomRightIndex);
                }
            }
        }

        /// <summary>
        ///  在不替换拓扑的情况下让复杂Graphic的全部顶点参与形变。
        /// </summary>
        /// <param name="vertexHelper">TMP或复杂Image生成的原始网格。</param>
        private void DeformExistingVertices(VertexHelper vertexHelper)
        {
            // 复杂图形沿自身真实顶点范围建立同一漏斗路径。
            var sourceBounds = CalculateBounds(sourceVertices);
            // 源边界完全退化为点时跳过没有空间意义的形变。
            if (sourceBounds.width <= Mathf.Epsilon && sourceBounds.height <= Mathf.Epsilon) return;

            // 同一Graphic内所有字形和顶点共享终点及曲线，避免字形间出现方向跳变。
            var flowContext = CreateFlowContext(sourceBounds);
            // 保留原网格拓扑，逐一更新已有顶点。
            for (var index = 0; index < vertexHelper.currentVertCount; index++)
            {
                // 从Graphic当前原始拓扑中读取一个完整UI顶点。
                var vertex = default(UIVertex);

                // 保留位置、颜色、纹理坐标和自定义顶点通道的原始数据。
                vertexHelper.PopulateUIVertex(ref vertex, index);

                // 复杂Graphic只修改已有顶点位置，不替换其业务拓扑。
                vertex.position = DeformPosition(vertex.position, flowContext);

                // 自定义材质保持全部额外UV不变，共享流动Shader才占用uv0.z传递进度。
                vertex = ApplySharedShaderProgress(vertex, flowContext);

                // 自定义材质使用顶点Alpha降级，共享流动Shader由片元阶段执行淡出。
                vertex.color = ApplyFade(
                    vertex.color,
                    flowContext.Progress,
                    flowContext.UseVertexFade,
                    flowContext.Configuration.FadeStart);

                // 将完成形变和淡出的顶点写回原索引位置。
                vertexHelper.SetUIVertex(vertex, index);
            }
        }

        /// <summary>
        ///  根据源边界、屏幕终点和当前进度创建本帧共享的路径参数。
        /// </summary>
        /// <param name="sourceBounds">Graphic原始本地边界。</param>
        /// <returns>全部顶点共用的不可变形变上下文。</returns>
        private FlowContext CreateFlowContext(Rect sourceBounds)
        {
            // 当前有效配置在Controller模式来自组控制器，独立模式来自组件自身序列化字段。
            var configuration = ResolveConfiguration();

            // 原始网格中心是子物体队形偏移和单体内部顶点偏移的共同基准。
            var sourceCenter = sourceBounds.center;

            // 屏幕终点转换到当前Graphic本地坐标，独立路径和异常降级都使用同一目标。
            var targetPoint = GetEndPointOS2D();

            // 默认没有额外队形偏移，独立组件的路径起点就是自身网格中心。
            var formationOffset = Vector2.zero;

            // 优先把Controller唯一主路径转换到当前Graphic本地空间。
            var usesGroupPath = TryCreateLocalGroupPath(
                sourceCenter,
                out var path,
                out formationOffset);

            // 不存在有效Controller路径时保持原有单组件独立运行能力。
            if (!usesGroupPath)
            {
                // 独立路径仍复用同一UIFlowPath2D数学实现和反向采样语义。
                path = UIFlowPath2D.CreateReversibleS(
                    sourceCenter,
                    targetPoint,
                    configuration.CurveControlDistanceRatio,
                    configuration.CurveBend,
                    configuration.MaximumCurveBend,
                    MaximumCurveBendRatio);
            }

            // Controller主路径的弦方向由全组共享，子物体不再按各自终点方向生成不同法线。
            var targetDirection = path.ChordDirection;

            // 统一主路径自身的弦长用于退化保护，位于终点附近的单个子物体仍会跟随全组路径。
            var targetDistance = path.ChordLength;

            // 投影半径覆盖矩形在目标方向上的完整半宽，用于计算前沿和尾沿相位。
            var sourceExtents = sourceBounds.size * 0.5f;
            // 将矩形半尺寸投影到目标方向，得到空间相位归一化半径。
            var projectionRadius = Mathf.Abs(targetDirection.x) * sourceExtents.x +
                                   Mathf.Abs(targetDirection.y) * sourceExtents.y;

            // 线性输入只在这里通过一次SmoothStep，CPU和Shader后续都复用该值。
            var progress = EvaluateFlowProgress(effectAmount);

            // 只有当前实际材质使用流动Shader时才读取顶点进度并在Shader中淡出。
            var useSharedFlowShader = UsesSharedFlowShader();

            // 将本帧全部顶点共用的曲线、进度和渲染路径保存为不可变上下文。
            return new FlowContext(
                sourceCenter,
                targetPoint,
                targetDirection,
                targetDistance,
                projectionRadius,
                path,
                formationOffset,
                configuration,
                progress,
                useSharedFlowShader);
        }

        /// <summary>
        ///  解析当前帧应当使用的Controller统一配置或单组件降级配置。
        /// </summary>
        /// <returns>已经完成全部数值边界保护的不可变网格形变参数。</returns>
        private UIFlowMeshConfiguration ResolveConfiguration()
        {
            // Controller模式必须忽略各子物体历史序列化差异，保证同组只有一套参数。
            if (hasGroupFlowPath) return groupConfiguration;

            // 独立组件继续支持工具转移动效等不经过组控制器的现有调用方。
            return CreateStandaloneConfiguration();
        }

        /// <summary>
        ///  把Controller提供的屏幕空间主路径转换到当前Graphic本地空间。
        /// </summary>
        /// <param name="sourceCenter">当前Graphic原始网格的本地中心。</param>
        /// <param name="localPath">成功时返回保持四个统一控制点的本地主路径。</param>
        /// <param name="formationOffset">当前子物体相对全组路径起点的本地队形偏移。</param>
        /// <returns>Controller路径完整且四个控制点均可转换时返回true。</returns>
        private bool TryCreateLocalGroupPath(
            Vector2 sourceCenter,
            out UIFlowPath2D localPath,
            out Vector2 formationOffset)
        {
            // 所有失败出口都返回确定的默认值，禁止上一帧路径泄漏到当前网格。
            localPath = default;
            // 默认不施加队形偏移，防止转换失败后残留旧组数据。
            formationOffset = Vector2.zero;

            // 未由Controller接管时直接进入单组件路径，不执行无意义坐标转换。
            if (!hasGroupFlowPath) return false;

            // UI网格坐标必须依附RectTransform；异常节点安全退回独立路径。
            if (!(transform is RectTransform rectTransform)) return false;

            // 统一路径起点转换到当前Graphic本地空间。
            if (!TryConvertScreenPointToLocal(
                    rectTransform,
                    groupFlowPathScreen.Start,
                    out var localStart))
                // 统一起点转换失败时整个组路径不可用。
                return false;

            // 第一个控制点原样转换，禁止按子物体方向重新计算弯曲法线。
            if (!TryConvertScreenPointToLocal(
                    rectTransform,
                    groupFlowPathScreen.FirstControlPoint,
                    out var localFirstControlPoint))
                // 第一个控制点无法转换时回退到独立路径。
                return false;

            // 第二个控制点同样只做坐标变换，保持全组主路径几何一致。
            if (!TryConvertScreenPointToLocal(
                    rectTransform,
                    groupFlowPathScreen.SecondControlPoint,
                    out var localSecondControlPoint))
                // 第二个控制点无法转换时禁止使用不完整的统一曲线。
                return false;

            // 统一终点转换失败时不能使用部分路径，完整退回独立模式计算。
            if (!TryConvertScreenPointToLocal(
                    rectTransform,
                    groupFlowPathScreen.End,
                    out var localEnd))
                // 终点转换失败时让调用方完整使用独立路径。
                return false;

            // 使用四个已经确定的控制点创建本地主路径，不派生任何子物体专属曲线。
            localPath = UIFlowPath2D.CreateCubic(
                localStart,
                localFirstControlPoint,
                localSecondControlPoint,
                localEnd);

            // 初始队形偏移保证进度为零时每个Graphic严格停留在自己的原始中心。
            formationOffset = sourceCenter - localStart;

            // 四个控制点全部转换成功，当前帧可以使用统一主路径。
            return true;
        }

        /// <summary>
        ///  将一个屏幕坐标安全转换到指定Graphic的本地坐标。
        /// </summary>
        /// <param name="rectTransform">当前Graphic使用的RectTransform。</param>
        /// <param name="screenPoint">Controller统一路径上的屏幕坐标。</param>
        /// <param name="localPoint">转换成功后的Graphic本地坐标。</param>
        /// <returns>Unity能够在当前Canvas平面上解析屏幕坐标时返回true。</returns>
        private bool TryConvertScreenPointToLocal(
            RectTransform rectTransform,
            Vector2 screenPoint,
            out Vector2 localPoint)
        {
            // 复用当前根Canvas相机，Overlay模式的空相机由Unity官方接口直接支持。
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(
                rectTransform,
                screenPoint,
                uiCamera,
                out localPoint);
        }

        /// <summary>
        ///  将当前Graphic的独立流动进度写入共享Shader使用的基础UV空闲分量。
        /// </summary>
        /// <param name="vertex">保留原始位置、颜色和纹理数据的UI顶点。</param>
        /// <param name="flowContext">包含共享Shader选择和本帧进度的不可变上下文。</param>
        /// <returns>为共享流动材质写入进度后的顶点。</returns>
        private static UIVertex ApplySharedShaderProgress(
            UIVertex vertex,
            FlowContext flowContext)
        {
            // 自定义材质可能自行使用uv0.z，非流动Shader绝对不能覆盖该通道。
            if (!flowContext.UseSharedFlowShader) return vertex;

#if UNITY_2020_2_OR_NEWER
            // 复制基础UV完整四维数据，只修改普通UGUI纹理采样不会使用的z分量。
            var uv0 = vertex.uv0;

            // 每个Graphic的全部顶点写入相同进度，合批后仍能保持错峰动画互不干扰。
            uv0.z = flowContext.Progress;

            // 将修改后的UV写回顶点，同时保留xy纹理坐标和原始w分量。
            vertex.uv0 = uv0;
#else
            // 旧版 UIVertex 的 uv0 只有 xy，独立进度放入额外顶点通道。
            var uv1 = vertex.uv1;
            uv1.x = flowContext.Progress;
            vertex.uv1 = uv1;
#endif

            // 返回能够直接写入VertexHelper的完整顶点。
            return vertex;
        }

        /// <summary>
        ///  计算单个顶点在当前贝塞尔漏斗曲面上的位置。
        /// </summary>
        /// <param name="originPosition">Graphic提供的原始本地顶点。</param>
        /// <param name="flowContext">本帧共享路径上下文。</param>
        /// <returns>保持原Z值的变形后本地顶点。</returns>
        private Vector3 DeformPosition(Vector3 originPosition, FlowContext flowContext)
        {
            // 起终点重合时仍平滑收束，避免除零和方向抖动。
            if (flowContext.TargetDistance <= MinimumFlowDistance)
            {
                // 源中心与终点重合时直接将顶点向收束点插值。
                var coincidentPosition = Vector2.Lerp(
                    new Vector2(originPosition.x, originPosition.y),
                    flowContext.TargetPoint,
                    flowContext.Progress);
                // 保留源顶点深度，只修改 UI 平面坐标。
                return new Vector3(coincidentPosition.x, coincidentPosition.y, originPosition.z);
            }

            // 将顶点偏移拆成沿目标方向和垂直目标方向的两个分量。
            var sourceOffset =
                new Vector2(originPosition.x, originPosition.y) - flowContext.SourceCenter;
            // 将顶点相对中心的偏移投影到主前进方向。
            var projectedOffset = Vector2.Dot(sourceOffset, flowContext.TargetDirection);

            // 越靠近终点的前沿顶点相位越快，整张网格形成连续拖尾而不是单角尖刺。
            var frontFactor = flowContext.ProjectionRadius > MinimumFlowDistance
                ? Mathf.Clamp01(
                    (projectedOffset + flowContext.ProjectionRadius) /
                    (flowContext.ProjectionRadius * 2f))
                : 0.5f;

            // 幂相位保证所有顶点从第一帧起连续移动，并在终点帧严格同时收束。
            var phaseExponent = 1f +
                                (1f - frontFactor) *
                                flowContext.Configuration.FlowDelay *
                                3f;
            // 按空间相位指数推导当前顶点的局部进度。
            var localProgress = Mathf.Pow(flowContext.Progress, phaseExponent);

            // 子物体相对全组起点的队形偏移随路径推进逐渐收束，终点严格归零。
            var formationScale = Mathf.Pow(
                Mathf.Max(0f, 1f - localProgress),
                flowContext.Configuration.FormationCollapsePower);

            // 全部子物体采样同一主路径，仅叠加逐渐归零的初始队形偏移。
            var pathCenter = flowContext.Path.EvaluatePosition(localProgress) +
                             flowContext.FormationOffset * formationScale;

            // 纵向长度和横向宽度分别收束，横向使用较软幂曲线形成漏斗截面。
            var longitudinalOffset = flowContext.TargetDirection * projectedOffset;
            // 去除纵向分量，得到垂直于路径的横向偏移。
            var transverseOffset = sourceOffset - longitudinalOffset;
            // 横向偏移按漏斗幂曲线逐步收束。
            var transverseScale = Mathf.Pow(
                Mathf.Max(0f, 1f - localProgress),
                flowContext.Configuration.FunnelPower);
            // 纵向偏移随局部进度线性缩短至零。
            var longitudinalScale = 1f - localProgress;

            // 所有顶点最终严格落在同一目标点，同时保留动画期间的连续面拓扑。
            var deformedPosition = pathCenter +
                                   longitudinalOffset * longitudinalScale +
                                   transverseOffset * transverseScale;
            // 把二维曲面结果与源顶点原有深度合并返回。
            return new Vector3(deformedPosition.x, deformedPosition.y, originPosition.z);
        }

        /// <summary>
        ///  对线性输入应用组件唯一的一次时间缓动。
        /// </summary>
        /// <param name="linearProgress">调用方提供的零到一线性进度。</param>
        /// <returns>首尾速度为零的平滑进度。</returns>
        public static float EvaluateFlowProgress(float linearProgress)
        {
            // 三次SmoothStep没有额外弹性或过冲，便于与线性UI过渡稳定组合。
            var progress = Mathf.Clamp01(linearProgress);
            // 使用标准三次 SmoothStep，让进度首尾速度为零。
            return progress * progress * (3f - 2f * progress);
        }

        /// <summary>
        ///  在动效尾段柔和降低顶点透明度。
        /// </summary>
        /// <param name="sourceColor">Graphic原始顶点颜色。</param>
        /// <param name="progress">已经应用时间缓动的当前网格进度。</param>
        /// <param name="useVertexFade">当前材质是否需要CPU顶点Alpha降级。</param>
        /// <param name="currentFadeStart">当前有效配置指定的淡出起点。</param>
        /// <returns>保留原始RGB并按需要调整Alpha的顶点颜色。</returns>
        private Color32 ApplyFade(
            Color32 sourceColor,
            float progress,
            bool useVertexFade,
            float currentFadeStart)
        {
            // 新版流体Shader已经使用同一进度淡出，CPU不能再叠乘第二次透明曲线。
            if (!useVertexFade) return sourceColor;

            // 尾段以前完整保留Graphic原始透明度和软边。
            if (progress <= currentFadeStart) return sourceColor;

            // 透明度再次使用标准平滑插值，但不改变几何时间进度。
            var fadeProgress = Mathf.InverseLerp(
                currentFadeStart,
                1f,
                progress);
            // 对淡出区间求反向 SmoothStep，得到剩余可见度。
            var opacity = 1f - fadeProgress * fadeProgress * (3f - 2f * fadeProgress);
            // 用剩余可见度缩放原 Alpha 并限制到字节范围。
            sourceColor.a = (byte)Mathf.Clamp(
                Mathf.RoundToInt(sourceColor.a * opacity),
                byte.MinValue,
                byte.MaxValue);
            // 返回 RGB 不变、仅按需淡出的顶点颜色。
            return sourceColor;
        }

        /// <summary>
        ///  根据图形本地尺寸解析实际细分段数。
        /// </summary>
        /// <param name="configuredSegments">该方向配置允许的最大细分段数。</param>
        /// <param name="localSize">图形在该方向上的本地尺寸。</param>
        /// <returns>按本地尺寸计算并限制到配置范围内的段数。</returns>
        private static int ResolveSegmentCount(int configuredSegments, float localSize)
        {
            // 小尺寸图形自动减面，大尺寸图形受配置上限保护。
            var sizeBasedSegments =
                Mathf.CeilToInt(Mathf.Abs(localSize) / MinimumLocalUnitsPerSegment);
            // 将尺寸估算的段数限制到最小细分与配置上限之间。
            return Mathf.Clamp(sizeBasedSegments, MinimumGridSegments, configuredSegments);
        }

        /// <summary>
        ///  计算一组UI顶点在Graphic本地坐标中的轴对齐边界。
        /// </summary>
        /// <param name="vertices">至少包含一个顶点的原始 UI 顶点列表。</param>
        /// <returns>覆盖全部源顶点的本地轴对齐矩形。</returns>
        private static Rect CalculateBounds(IReadOnlyList<UIVertex> vertices)
        {
            // 以首顶点初始化二维边界下界。
            var minimum = new Vector2(vertices[0].position.x, vertices[0].position.y);
            // 同一首顶点也作为边界上界起点。
            var maximum = minimum;
            // 遍历其余顶点扩展边界。
            for (var index = 1; index < vertices.Count; index++)
            {
                // 取顶点的本地 XY 坐标参与矩形范围计算。
                var position =
                    new Vector2(vertices[index].position.x, vertices[index].position.y);
                // 按分量更新最小坐标。
                minimum = Vector2.Min(minimum, position);
                // 按分量更新最大坐标。
                maximum = Vector2.Max(maximum, position);
            }

            // 返回覆盖全部顶点的起点与尺寸矩形。
            return new Rect(minimum, maximum - minimum);
        }

        /// <summary>
        ///  查找最接近指定空间角点的源顶点。
        /// </summary>
        /// <param name="cornerPosition">要匹配的 Graphic 本地边界角点。</param>
        /// <returns>距离指定角点最近的源顶点副本。</returns>
        private UIVertex FindClosestVertex(Vector2 cornerPosition)
        {
            // 先把首个源顶点作为最近候选。
            var closestVertex = sourceVertices[0];
            // 缓存首候选到目标角点的距离平方，避免开方。
            var closestDistance =
                (new Vector2(closestVertex.position.x, closestVertex.position.y) -
                 cornerPosition).sqrMagnitude;

            // 检查其余源顶点，逐步保留更近的候选。
            for (var index = 1; index < sourceVertices.Count; index++)
            {
                // 读取当前待比较的顶点。
                var vertex = sourceVertices[index];
                // 计算其到目标角点的本地距离平方。
                var distance =
                    (new Vector2(vertex.position.x, vertex.position.y) -
                     cornerPosition).sqrMagnitude;
                // 距离没有改善时保留已有候选。
                if (distance >= closestDistance) continue;

                // 保存当前更近的源顶点及其全部通道。
                closestVertex = vertex;
                // 更新最短距离供后续候选比较。
                closestDistance = distance;
            }

            // 返回空间上最接近目标角点的源顶点。
            return closestVertex;
        }

        /// <summary>
        ///  双线性插值四角UI顶点的全部通道。
        /// </summary>
        /// <param name="bottomLeft">左下角源顶点。</param>
        /// <param name="topLeft">左上角源顶点。</param>
        /// <param name="topRight">右上角源顶点。</param>
        /// <param name="bottomRight">右下角源顶点。</param>
        /// <param name="horizontalRatio">从左边到右边的插值比例。</param>
        /// <param name="verticalRatio">从下边到上边的插值比例。</param>
        /// <returns>保留全部顶点通道的双线性插值结果。</returns>
        private static UIVertex BilinearInterpolate(
            UIVertex bottomLeft,
            UIVertex topLeft,
            UIVertex topRight,
            UIVertex bottomRight,
            float horizontalRatio,
            float verticalRatio)
        {
            // 先沿底边插值得到当前列的下端顶点。
            var bottom = LerpVertex(bottomLeft, bottomRight, horizontalRatio);
            // 沿顶边使用相同横向权重取得上端顶点。
            var top = LerpVertex(topLeft, topRight, horizontalRatio);
            // 再在上下两个结果之间按纵向比例插值。
            return LerpVertex(bottom, top, verticalRatio);
        }

        /// <summary>
        ///  插值两个UI顶点的位置、颜色、全部UV、法线和切线。
        /// </summary>
        /// <param name="start">插值起点的 UI 顶点。</param>
        /// <param name="end">插值终点的 UI 顶点。</param>
        /// <param name="progress">各顶点通道共用的插值权重。</param>
        /// <returns>位置、颜色、UV、法线和切线分别插值后的顶点。</returns>
        private static UIVertex LerpVertex(UIVertex start, UIVertex end, float progress)
        {
            // 复制起点作为输出基础，保留未显式改写的字段。
            var vertex = start;
            // 对本地位置进行不钳制的线性插值。
            vertex.position = Vector3.LerpUnclamped(start.position, end.position, progress);
            // 按相同进度插值顶点颜色。
            vertex.color = Color32.Lerp(start.color, end.color, progress);
            // 插值基础 UV，包括共享 Shader 使用的附加分量。
            vertex.uv0 = Vector4.LerpUnclamped(start.uv0, end.uv0, progress);
            // 保留并插值第二组 UV 数据。
            vertex.uv1 = Vector4.LerpUnclamped(start.uv1, end.uv1, progress);
            // 保留并插值第三组 UV 数据。
            vertex.uv2 = Vector4.LerpUnclamped(start.uv2, end.uv2, progress);
            // 保留并插值第四组 UV 数据。
            vertex.uv3 = Vector4.LerpUnclamped(start.uv3, end.uv3, progress);
            // 插值源网格法线，兼容需要法线的自定义 Graphic。
            vertex.normal = Vector3.LerpUnclamped(start.normal, end.normal, progress);
            // 插值源网格切线，保留自定义材质需要的通道。
            vertex.tangent = Vector4.LerpUnclamped(start.tangent, end.tangent, progress);
            // 返回全部相关通道已插值的顶点。
            return vertex;
        }

        /// <summary>
        ///  将屏幕终点转换为当前Graphic的本地二维坐标。
        /// </summary>
        /// <returns>终点的本地坐标；转换失败时返回矩形中心，非矩形节点返回零。</returns>
        private Vector2 GetEndPointOS2D()
        {
            // 取得当前 Graphic 进行屏幕投影所需的矩形平面。
            var rectTransform = transform as RectTransform;
            // 异常非矩形节点使用本地原点降级。
            if (!rectTransform) return Vector2.zero;

            // 嵌套Canvas换父后始终重新核对rootCanvas相机语义。
            RefreshUICamera();

            // Overlay传空相机，Camera和World Canvas传根Canvas相机，统一得到本地坐标。
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rectTransform,
                    new Vector2(endScreenPoint.x, endScreenPoint.y),
                    uiCamera,
                    out var localPoint))
                // 投影成功时直接采用解析出的本地终点。
                return localPoint;

            // 相机射线无法命中当前平面时保留矩形中心，禁止产生未初始化终点。
            return rectTransform.rect.center;
        }

        /// <summary>
        ///  使用兼容缓存重新计算到屏幕终点的旧版顶点距离顺序。
        /// </summary>
        private void UpdateDistanceIndexFromCachedVertices()
        {
            // 尚未通过UpdateOriginVertices取得缓存时无需主动强制Canvas重建。
            if (originVerticesOS == null || originVerticesOS.Length == 0) return;

            // 将统一屏幕终点转换到兼容顶点缓存的本地空间。
            var endPointOS = GetEndPointOS2D();
            // 按顶点到终点的距离平方排序，并保存原始顶点索引。
            distanceIndex = originVerticesOS
                .Select((vertex, index) => new { vertex, index })
                .OrderBy(pair =>
                    (new Vector2(pair.vertex.x, pair.vertex.y) - endPointOS).sqrMagnitude)
                .Select(pair => pair.index)
                .ToArray();
        }

        /// <summary>
        ///  初始化Graphic、CanvasRenderer和根Canvas相机引用。
        /// </summary>
        private void InitializeReferences()
        {
            // UIFlowMeshEffect只修改同一物体上的Graphic和CanvasRenderer。
            if (!graphic) graphic = GetComponent<Graphic>();
            // 补齐同节点 CanvasRenderer 引用以支持兼容网格读取。
            if (!render) render = GetComponent<CanvasRenderer>();

            // TMP引用只用于专用OnPreRenderText路径，普通Image会稳定保持为空。
            textTMP = GetComponent<TMP_Text>();

            // 相机可能随运行时全屏特效层换父而变化，不能只在Awake缓存一次。
            RefreshUICamera();
        }

        /// <summary>
        ///  根据当前Graphic所属的根Canvas刷新屏幕坐标转换相机。
        /// </summary>
        private void RefreshUICamera()
        {
            // Graphic.canvas可正确返回运行时嵌套排序Canvas，缺失时再向父级查找。
            var ownerCanvas = graphic ? graphic.canvas : GetComponentInParent<Canvas>();
            // 按根 Canvas 的实际渲染模式更新坐标转换相机。
            uiCamera = UIFlowCanvasCamera.Resolve(ownerCanvas);
        }

        /// <summary>
        ///  在Graphic没有自定义材质时安装所有UIFlowMeshEffect共同使用的流动材质。
        /// </summary>
        /// <remarks>
        ///  Graphic材质槽显示None时，<see cref="Graphic.material"/>仍会返回defaultMaterial，
        ///  因此必须比较两者才能区分默认材质与用户显式配置的特殊材质。
        /// </remarks>
        /// <param name="updateVersion">本次材质调用开始时捕获的更新版本。</param>
        private void InitializeSharedFlowMaterial(int updateVersion)
        {
            // 缺少Graphic时没有可安装材质的渲染目标，保持CPU路径安全返回。
            if (!IsCurrentMaterialUpdate(updateVersion) || !graphic) return;

            // TMP必须保留字体图集和SDF材质，只使用专用顶点回调完成CPU形变与淡出。
            if (graphic is TMP_Text) return;

            // 读取Graphic当前实际返回的材质，包括材质槽为空时自动提供的defaultMaterial。
            var currentMaterial = graphic.material;

            // 与defaultMaterial不同表示用户已经配置特殊材质，任何流动逻辑都不能覆盖。
            var hasCustomMaterial =
                currentMaterial && currentMaterial != graphic.defaultMaterial;

            // 自定义材质完整保留；若它本身使用流动Shader，顶点通道仍会自动提供进度。
            if (hasCustomMaterial) return;

            // 没有共享材质模板时保留Graphic默认材质，并使用CPU曲面和顶点Alpha降级。
            if (!materialPrefab)
            {
                // 明确提示当前只缺少可选Shader表现，核心几何流动仍然可以正常执行。
                Debug.LogWarning(
                    $"UIFlowMeshEffect“{name}”未配置共享流动材质，将保留原材质并使用CPU连续曲面。",
                    this);

                // CPU路径不需要创建或安装任何运行时材质。
                return;
            }

            // setter同步回调前先登记安装关系，新组或销毁清理才能识别本组件拥有的材质。
            installedSharedFlowMaterial = materialPrefab;
            // 把共享资产写入 Graphic；同步回调发生前所有权已登记。
            graphic.material = materialPrefab;
            // setter已经标脏；返回调用方复查版本，禁止旧调用覆盖回调建立的新所有权。
        }

        /// <summary>
        ///  判断当前Graphic是否正在使用可读取顶点独立进度的流动Shader。
        /// </summary>
        /// <returns>当前材质与共享模板使用同一Shader时返回true，否则返回false。</returns>
        private bool UsesSharedFlowShader()
        {
            // Graphic或材质模板缺失时只能使用CPU顶点淡出路径。
            if (!graphic || !materialPrefab) return false;

            // 读取Graphic基础材质而非materialForRendering，避免Mask临时材质影响能力判断。
            var currentMaterial = graphic.material;

            // 同Shader的用户材质同样支持顶点进度，同时仍能保留用户自己的材质参数。
            if (!currentMaterial || currentMaterial.shader != materialPrefab.shader) return false;
#if !UNITY_2020_2_OR_NEWER
            var canvas = graphic.canvas;
            if (canvas)
            {
                var channels = canvas.additionalShaderChannels;
                if ((channels & AdditionalCanvasShaderChannels.TexCoord1) == 0)
                    canvas.additionalShaderChannels = channels | AdditionalCanvasShaderChannels.TexCoord1;
            }
#endif
            return true;
        }

        /// <summary>
        ///  请求Graphic在本帧标准Canvas流程中重新生成顶点。
        /// </summary>
        private void MarkVerticesDirty()
        {
            // OnDisable仍需恢复网格，只有销毁才停止；标脏回调可能在同一调用栈移除本组件。
            if (isDestroying || !this) return;
            // 尚未缓存 Graphic 时重新查找当前节点的渲染组件。
            if (!graphic) graphic = GetComponent<Graphic>();

            // TMP只有在属性变化标记成立时才会重新GenerateTextMesh并触发OnPreRenderText。
            if (!textTMP) textTMP = GetComponent<TMP_Text>();
            // 通知 TMP 重新生成文字网格，使启停或参数变化及时生效。
            if (textTMP) textTMP.havePropertiesChanged = true;

            // 保留标准SetVerticesDirty语义，普通Image和TMP都进入各自的Canvas重建队列。
            if (graphic) graphic.SetVerticesDirty();
        }
    }
}
