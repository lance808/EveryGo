using System;

namespace EveryGo
{
    /// <summary>面板尺寸计算：默认 4×72，密度 5/6 时方块与窗口按比例收窄。</summary>
    internal static class LayoutMetrics
    {
        public const double WindowShadowMargin = 18;
        public const double CardBorderWidth = 1;
        public const double CardPaddingX = 14;
        public const double ContentTopPadding = 6;
        public const double ToolbarHeight = 28;
        public const double ToolbarToGridGap = 8;
        public const double GridGap = 10;
        /// <summary>折叠模式：网格与翻页条之间的间隙。</summary>
        public const double PagerGap = 6;
        /// <summary>折叠模式上下箭头条高度。</summary>
        public const double PagerHeight = 20;
        public const double ContentBottomPadding = 14;
        public const double TileRadius = 14;
        public const double IconSize = 44;
        public const double LabelGap = 4;
        public const double LabelHeight = 14;

        public static double TileSize(int columns)
        {
            // 4 → 72, 5 → 64, 6 → 56
            return 72 - (columns - 4) * 8;
        }

        public static double IconSizeFor(int columns)
        {
            // 4 → 44, 5 → 40, 6 → 36
            return 44 - (columns - 4) * 4;
        }

        public static double GridWidth(int columns)
        {
            return columns * TileSize(columns) + (columns - 1) * GridGap;
        }

        public static double WindowWidth(int columns)
        {
            return WindowShadowMargin * 2
                + CardBorderWidth * 2
                + CardPaddingX * 2
                + GridWidth(columns);
        }

        public static double GridHeight(int rows, double tileSize)
        {
            int safeRows = Math.Max(1, rows);
            return safeRows * tileSize + (safeRows - 1) * GridGap;
        }

        /// <summary>含名称行的单行高度：方块 + 4px 间隙 + 14px 文字。</summary>
        public static double ItemHeight(int columns, bool withLabel)
        {
            return TileSize(columns) + (withLabel ? LabelGap + LabelHeight : 0);
        }

        public static double GridHeight(int rows, int columns, bool withLabels)
        {
            int safeRows = Math.Max(1, rows);
            return safeRows * ItemHeight(columns, withLabels) + (safeRows - 1) * GridGap;
        }

        /// <summary>卡片外框高度：窗口透明边距 + 卡片边框 + 内边距 + 工具栏 + 间隙 + 底部内边距。</summary>
        public static double ChromeHeight()
        {
            return WindowShadowMargin * 2
                + CardBorderWidth * 2
                + ContentTopPadding
                + ToolbarHeight
                + ToolbarToGridGap
                + ContentBottomPadding;
        }

        /// <summary>折叠模式多出的一条翻页箭头：间隙 + 条高。</summary>
        public static double PagerChromeHeight()
        {
            return PagerGap + PagerHeight;
        }

        /// <summary>折叠模式窗口高：一行方块 + 翻页条。</summary>
        public static double CollapsedWindowHeight(int columns, bool withLabels)
        {
            return ChromeHeight() + PagerChromeHeight() + ItemHeight(columns, withLabels);
        }

        public static double WindowHeight(int rows, int columns, bool withLabels)
        {
            return ChromeHeight() + GridHeight(rows, columns, withLabels);
        }

        public static int RowCount(int appCount, int columns)
        {
            int count = Math.Max(0, appCount);
            if (count == 0) return 1;
            return (int)Math.Ceiling(count / (double)columns);
        }

        /// <summary>折叠模式最多可翻的总行数；空面板也保留「＋」这一行。</summary>
        public static int PageCount(int totalItems, int columns)
        {
            return Math.Max(1, RowCount(Math.Max(1, totalItems), columns));
        }

        /// <summary>把目标行钳制在 [0, 总行数-1]。</summary>
        public static int ClampRow(int row, int totalItems, int columns)
        {
            int max = PageCount(totalItems, columns) - 1;
            if (row < 0) return 0;
            if (row > max) return max;
            return row;
        }

        /// <summary>折叠模式下单个滚轮刻度固定翻一行。</summary>
        public static int WheelRows()
        {
            return 1;
        }

        /// <summary>折叠模式网格相对整格的纵向偏移（让当前行对齐网格顶部）。</summary>
        public static double CollapsedOffset(int row, int columns, bool withLabels)
        {
            return Math.Max(0, row) * (ItemHeight(columns, withLabels) + GridGap);
        }

        /// <summary>
        /// 拖动排序使用的槽位总数：折叠模式把最后一行补齐到整列，与 RenderGrid 的布局一致。
        /// </summary>
        public static int LayoutItems(int itemCount, int columns, bool collapsed)
        {
            int count = Math.Max(1, itemCount);
            if (columns <= 0) return count;
            if (collapsed && count > columns)
            {
                return (int)Math.Ceiling(count / (double)columns) * columns;
            }
            return count;
        }

        /// <summary>拖动排序：第 index 个槽位的左上角 X（含最后一行整行居中的情况）。</summary>
        public static double SlotLeft(int index, int columns, int layoutItems, bool centeredRows)
        {
            if (columns <= 0) return 0;
            int safeIndex = Math.Max(0, index);
            int row = safeIndex / columns;
            int rowStart = row * columns;
            int rowCount = Math.Min(columns, Math.Max(1, layoutItems - rowStart));
            double tileSize = TileSize(columns);
            double rowWidth = rowCount * tileSize + (rowCount - 1) * GridGap;
            double left = centeredRows ? Math.Max(0, (GridWidth(columns) - rowWidth) / 2.0) : 0;
            return left + (safeIndex - rowStart) * (tileSize + GridGap);
        }

        /// <summary>拖动排序：第 index 个槽位的左上角 Y。</summary>
        public static double SlotTop(int index, int columns, bool withLabels)
        {
            if (columns <= 0) return 0;
            int row = Math.Max(0, index) / columns;
            return row * (ItemHeight(columns, withLabels) + GridGap);
        }
    }
}
