using System;
using System.Collections.Generic;
using System.Linq;

namespace IslandBar
{
    /// <summary>工作列項目的順序：拖曳換位置、空間不夠時誰先顯示</summary>
    internal static class TaskbarOrder
    {
        /// <summary>
        /// 把看得到的第 from 個拖到第 to 個的位置，回傳整份清單的新順序。
        /// 清單裡還有現在沒顯示的（沒在播歌、放不下），它們留在原來的鄰居旁邊。
        /// </summary>
        public static List<string> Move(IEnumerable<string> all, IReadOnlyList<string> visible, int from, int to)
        {
            var list = (all ?? Array.Empty<string>()).ToList();
            if (from == to || from < 0 || to < 0 || from >= visible.Count || to >= visible.Count) return list;
            string id = visible[from], anchor = visible[to];
            if (!list.Contains(id) || !list.Contains(anchor)) return list;
            list.Remove(id);
            int at = list.IndexOf(anchor);
            list.Insert(to > from ? at + 1 : at, id);   // 往右拖：放在它後面；往左拖：放在它前面
            return list;
        }

        /// <summary>
        /// 空間不夠時誰先拿位置。在工作列上拖曳只換位置，不會因為換了順序就把別的項目擠掉，
        /// 所以拖曳前的順序另外記著；沒拖過（priority 是空的）就照清單的順序。
        /// </summary>
        public static List<T> ByPriority<T>(IReadOnlyList<T> items, Func<T, string> id, IReadOnlyList<string> priority)
        {
            if (priority == null || priority.Count == 0) return items.ToList();
            var rank = new Dictionary<string, int>();
            for (int i = 0; i < priority.Count; i++) rank.TryAdd(priority[i], i);
            return items.OrderBy(x => rank.TryGetValue(id(x), out int r) ? r : int.MaxValue).ToList();   // OrderBy 是穩定排序
        }
    }
}
