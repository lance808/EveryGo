using System;

namespace EveryGo
{
    /// <summary>
    /// 拖动排序的纯计算：顺序移动、让位下标与落点换算。
    /// 不依赖任何 WPF 类型，自检可直接验证跨行排序的边界。
    /// </summary>
    internal static class ReorderMath
    {
        /// <summary>把 from 位置的元素移动到 to 位置（to 为移动后的最终下标），返回新顺序。</summary>
        public static int[] Move(int[] order, int from, int to)
        {
            if (order == null || order.Length == 0) return new int[0];
            int[] result = new int[order.Length];
            if (order.Length == 1)
            {
                result[0] = order[0];
                return result;
            }

            int source = Clamp(from, 0, order.Length - 1);
            int target = Clamp(to, 0, order.Length - 1);
            if (source == target)
            {
                Array.Copy(order, result, order.Length);
                return result;
            }

            int value = order[source];
            if (source < target)
            {
                for (int i = 0; i < source; i++) result[i] = order[i];
                for (int i = source; i < target; i++) result[i] = order[i + 1];
                result[target] = value;
                for (int i = target + 1; i < order.Length; i++) result[i] = order[i];
            }
            else
            {
                for (int i = 0; i < target; i++) result[i] = order[i];
                result[target] = value;
                for (int i = target + 1; i <= source; i++) result[i] = order[i - 1];
                for (int i = source + 1; i < order.Length; i++) result[i] = order[i];
            }
            return result;
        }

        /// <summary>
        /// 让位下标：拖动项从 from 移到 to 后，原本 index 处的项应显示到哪个槽位。
        /// 与 Move 严格互补，用于拖动过程中的实时让位动画。
        /// </summary>
        public static int ShiftedIndex(int index, int from, int to)
        {
            if (index == from) return to;
            if (from < to && index > from && index <= to) return index - 1;
            if (from > to && index >= to && index < from) return index + 1;
            return index;
        }

        /// <summary>
        /// 将拖动指针（网格内容坐标，DIP）换算成应用列表中的最终插入下标。
        /// itemCount 含末尾的「＋」，appCount 仅应用数量；layoutItems 为按整行补齐后的槽位数。
        /// 指针落在「＋」、补位空槽或最后一项右半边时，插入下标钳制到 appCount-1。
        /// </summary>
        public static int ResolveInsertIndex(
            double x,
            double y,
            int columns,
            int itemCount,
            int appCount,
            bool withLabels,
            int layoutItems,
            bool centeredRows)
        {
            if (appCount <= 0) return 0;

            int safeColumns = Math.Max(1, columns);
            int layoutCount = Math.Max(itemCount, layoutItems);
            int rows = Math.Max(1, (int)Math.Ceiling(layoutCount / (double)safeColumns));
            double tileSize = LayoutMetrics.TileSize(safeColumns);
            double rowStep = LayoutMetrics.ItemHeight(safeColumns, withLabels) + LayoutMetrics.GridGap;
            double columnStep = tileSize + LayoutMetrics.GridGap;

            int row = (int)Math.Floor(Math.Max(0, y) / rowStep);
            if (row > rows - 1) row = rows - 1;
            if (row < 0) row = 0;

            int rowStart = row * safeColumns;
            int rowCount = Math.Min(safeColumns, Math.Max(1, layoutCount - rowStart));
            double rowOffset = centeredRows ? LayoutMetrics.SlotLeft(0, safeColumns, layoutCount, true) : 0;

            double localX = Math.Max(0, x - rowOffset);
            int column = (int)Math.Floor(localX / columnStep);
            bool afterCell;
            if (column >= rowCount)
            {
                column = rowCount - 1;
                afterCell = true;
            }
            else
            {
                if (column < 0) column = 0;
                double inCell = localX - column * columnStep;
                afterCell = inCell > tileSize * 0.5;
            }

            int slot = rowStart + column;
            int target = afterCell ? slot + 1 : slot;
            if (target > appCount - 1) target = appCount - 1;
            if (target < 0) target = 0;
            return target;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
