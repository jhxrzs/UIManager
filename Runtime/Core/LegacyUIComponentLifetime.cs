#if !UNITY_2022_2_OR_NEWER
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace JH
{
    /// <summary>旧版 Unity 的组件销毁令牌，可区分移除组件和销毁整个 GameObject。</summary>
    internal sealed class LegacyUIComponentLifetime : IPlayerLoopItem
    {
        private readonly MonoBehaviour _owner;
        private readonly CancellationTokenSource _source = new CancellationTokenSource();

        internal LegacyUIComponentLifetime(MonoBehaviour owner)
        {
            _owner = owner;
            Token = _source.Token;

            // 从未激活的对象不会收到 OnDestroy，首次激活前由 PlayerLoop 观察对象存活。
            if (Application.isPlaying && !owner.gameObject.activeInHierarchy)
                PlayerLoopHelper.AddAction(PlayerLoopTiming.Update, this);
        }

        internal CancellationToken Token { get; }

        public bool MoveNext()
        {
            if (Token.IsCancellationRequested) return false;
            if (_owner) return !_owner.gameObject.activeInHierarchy;

            Cancel();
            return false;
        }

        internal void Cancel()
        {
            if (Token.IsCancellationRequested) return;
            try
            {
                _source.Cancel();
            }
            finally
            {
                _source.Dispose();
            }
        }
    }
}
#endif
