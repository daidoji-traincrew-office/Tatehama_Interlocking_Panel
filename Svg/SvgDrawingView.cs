using System;
using System.Windows;
using System.Windows.Media;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>初期描画範囲を固定原点としてベクター描画する。</summary>
    public sealed class SvgDrawingView : FrameworkElement
    {
        private DrawingGroup drawing;
        private Rect bounds;
        private SvgPanelDocument document;

        /// <summary>表示する文書を交換する。</summary>
        public void SetDocument(SvgPanelDocument document)
        {
            if (drawing != null) drawing.Changed -= OnDrawingChanged;
            drawing = document.Drawing;
            this.document = document;
            bounds = document.Bounds;
            drawing.Changed += OnDrawingChanged;
            InvalidateMeasure();
            InvalidateVisual();
        }

        /// <summary>状態変更後のDrawingを再描画する。</summary>
        private void OnDrawingChanged(object sender, EventArgs e) => InvalidateVisual();

        /// <summary>ズーム変更後は局所画像も新しい画素密度で描画する。</summary>
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == LayoutTransformProperty) InvalidateVisual();
        }

        /// <summary>初期範囲をスクロール領域の大きさとする。</summary>
        protected override Size MeasureOverride(Size availableSize) => bounds.IsEmpty ? new Size() : new Size(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));

        /// <summary>状態変更によるBounds変動に影響されない原点で描画する。</summary>
        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            if (drawing == null || bounds.IsEmpty) return;
            drawingContext.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (PresentationSource.FromVisual(this)?.RootVisual is Visual root)
            {
                var transform = TransformToAncestor(root);
                var start = transform.Transform(new Point());
                var end = transform.Transform(new Point(1, 0));
                scale *= (end - start).Length;
            }
            document.Draw(drawingContext, scale);
            drawingContext.Pop();
        }
    }
}
