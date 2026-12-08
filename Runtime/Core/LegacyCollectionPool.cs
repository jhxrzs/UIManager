#if !UNITY_2021_1_OR_NEWER
using System.Collections.Generic;

namespace JH
{
    // 显隐调度在 Unity 主线程运行，集合归还时清除元素引用。
    internal abstract class LegacyCollectionPool<TCollection, T> where TCollection : ICollection<T>, new()
    {
        private const int MaxRetainedCollections = 64;
        private static readonly Stack<TCollection> Available = new Stack<TCollection>();

        internal static TCollection Get() => Available.Count == 0 ? new TCollection() : Available.Pop();

        internal static void Release(TCollection collection)
        {
            collection.Clear();
            if (Available.Count < MaxRetainedCollections) Available.Push(collection);
        }
    }

    internal sealed class ListPool<T> : LegacyCollectionPool<List<T>, T> { }

    internal sealed class HashSetPool<T> : LegacyCollectionPool<HashSet<T>, T> { }
}
#endif
