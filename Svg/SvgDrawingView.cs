using System;
using System.Windows;
using System.Windows.Media;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>SVGページの原点と領域を保ってベクター描画する。</summary>
    public sealed class SvgDrawingView : FrameworkElement
    {
        private readonly Brush pageBackground = new SolidColorBrush(Color.FromRgb(0x4B, 0x64, 0x64));
        private DrawingGroup drawing;
        private Rect bounds;
        private SvgPanelDocument document;
        private SvgLayerHitTest layerHitTest;

        /// <summary>表示する文書を交換する。</summary>
        public void SetDocument(SvgPanelDocument document)
        {
            if (drawing != null) drawing.Changed -= OnDrawingChanged;
            drawing = document.Drawing;
            this.document = document;
            layerHitTest = new SvgLayerHitTest(document);
            bounds = document.PageBounds;
            drawing.Changed += OnDrawingChanged;
            InvalidateMeasure();
            InvalidateVisual();
        }

        /// <summary>状態変更後のDrawingを再描画する。</summary>
        private void OnDrawingChanged(object sender, EventArgs e) => InvalidateVisual();

        /// <summary>このビューの局所座標から、最前面の物体が所属するレイヤーを取得する。</summary>
        public SvgPart HitTestLayer(Point point) => layerHitTest?.HitTest(new Point(point.X + bounds.X, point.Y + bounds.Y));

        /// <summary>ズーム変更後は局所画像も新しい画素密度で描画する。</summary>
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == LayoutTransformProperty) InvalidateVisual();
        }

        /// <summary>ページサイズをスクロール領域の大きさとする。</summary>
        protected override Size MeasureOverride(Size availableSize) => bounds.IsEmpty ? new Size() : new Size(bounds.Width, bounds.Height);

        /// <summary>ページ原点へ移動し、ページ外の描画を切り取る。</summary>
        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            if (drawing == null || bounds.IsEmpty) return;
            drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, bounds.Width, bounds.Height)));
            drawingContext.DrawRectangle(pageBackground, null, new Rect(0, 0, bounds.Width, bounds.Height));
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
            drawingContext.Pop();
        }
    }
}
