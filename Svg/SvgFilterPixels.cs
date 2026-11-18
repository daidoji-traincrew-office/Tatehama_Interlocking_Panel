using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>乗算済みRGBAでSVGフィルターを評価する。</summary>
    internal sealed class SvgFilterPixels
    {
        private readonly int width;
        private readonly int height;
        private readonly float[] pixels;
        private readonly bool linear;

        /// <summary>透明な画像領域を確保する。</summary>
        private SvgFilterPixels(int width, int height, bool linear)
        {
            this.width = width;
            this.height = height;
            this.linear = linear;
            pixels = new float[checked(width * height * 4)];
        }

        /// <summary>WPF画像をSVG色空間で評価し、最終結果をWPF画像へ戻す。</summary>
        internal static BitmapSource Apply(BitmapSource source, SvgFilterDefinition definition, Rect box, Rect region, double scaleX, double scaleY)
        {
            var graphic = FromBitmap(source);
            var alpha = new SvgFilterPixels(graphic.width, graphic.height, false);
            for (int i = 3; i < graphic.pixels.Length; i += 4) alpha.pixels[i] = graphic.pixels[i];
            var results = new Dictionary<string, SvgFilterPixels>(StringComparer.Ordinal) { ["SourceGraphic"] = graphic, ["SourceAlpha"] = alpha };
            SvgFilterPixels previous = graphic;
            foreach (var primitive in definition.Element.Elements())
            {
                bool workingLinear = (string)primitive.Attribute("color-interpolation-filters") is string space ? space != "sRGB" : definition.Linear;
                var input = Input((string)primitive.Attribute("in"), previous, results).Convert(workingLinear);
                var second = Input((string)primitive.Attribute("in2"), previous, results).Convert(workingLinear);
                SvgFilterPixels output;
                switch (primitive.Name.LocalName)
                {
                    case "feGaussianBlur":
                        var deviations = SvgFilterDefinition.Values((string)primitive.Attribute("stdDeviation"));
                        double sx = deviations.Length == 0 ? 0 : definition.PrimitiveDistance(deviations[0].ToString(System.Globalization.CultureInfo.InvariantCulture), box, true) * scaleX;
                        double sy = deviations.Length == 0 ? 0 : definition.PrimitiveDistance(deviations[Math.Min(1, deviations.Length - 1)].ToString(System.Globalization.CultureInfo.InvariantCulture), box, false) * scaleY;
                        output = input.Blur(Math.Max(0, sx), Math.Max(0, sy));
                        break;
                    case "feOffset":
                        output = input.Offset(definition.PrimitiveDistance((string)primitive.Attribute("dx"), box, true) * scaleX, definition.PrimitiveDistance((string)primitive.Attribute("dy"), box, false) * scaleY);
                        break;
                    case "feFlood": output = input.Flood(primitive); break;
                    case "feComposite": output = input.Composite(second, primitive); break;
                    case "feMerge":
                        output = new SvgFilterPixels(input.width, input.height, workingLinear);
                        foreach (var node in primitive.Elements().Where(e => e.Name.LocalName == "feMergeNode"))
                            output = Input((string)node.Attribute("in"), previous, results).Convert(workingLinear).Over(output);
                        break;
                    default: output = input; break;
                }
                output = output.Crop(definition.PrimitiveRegion(primitive, box, region), region, scaleX, scaleY);
                previous = output;
                string name = (string)primitive.Attribute("result");
                if (!string.IsNullOrWhiteSpace(name) && name != "SourceGraphic" && name != "SourceAlpha") results[name] = output;
            }
            return previous.Convert(false).ToBitmap();
        }

        /// <summary>入力名の省略と未定義入力を処理する。</summary>
        private static SvgFilterPixels Input(string name, SvgFilterPixels previous, Dictionary<string, SvgFilterPixels> results)
        {
            if (string.IsNullOrWhiteSpace(name)) return previous;
            return results.TryGetValue(name, out var value) ? value : new SvgFilterPixels(previous.width, previous.height, previous.linear);
        }

        /// <summary>WPFのBGRA画像を乗算済みRGBAへ変換する。</summary>
        private static SvgFilterPixels FromBitmap(BitmapSource bitmap)
        {
            var bytes = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
            bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
            var result = new SvgFilterPixels(bitmap.PixelWidth, bitmap.PixelHeight, false);
            for (int i = 0; i < bytes.Length; i += 4)
            {
                result.pixels[i] = bytes[i + 2] / 255f;
                result.pixels[i + 1] = bytes[i + 1] / 255f;
                result.pixels[i + 2] = bytes[i] / 255f;
                result.pixels[i + 3] = bytes[i + 3] / 255f;
            }
            return result;
        }

        /// <summary>乗算済み成分を保ったままsRGBとlinearRGBを変換する。</summary>
        private SvgFilterPixels Convert(bool targetLinear)
        {
            if (linear == targetLinear) return this;
            var result = new SvgFilterPixels(width, height, targetLinear);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                float alpha = pixels[i + 3];
                result.pixels[i + 3] = alpha;
                if (alpha == 0) continue;
                for (int c = 0; c < 3; c++)
                {
                    double value = Math.Clamp(pixels[i + c] / alpha, 0, 1);
                    result.pixels[i + c] = (float)((targetLinear ? ToLinear(value) : ToSrgb(value)) * alpha);
                }
            }
            return result;
        }

        /// <summary>sRGBの伝達関数を逆変換する。</summary>
        private static double ToLinear(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);

        /// <summary>線形値へsRGBの伝達関数を適用する。</summary>
        private static double ToSrgb(double value) => value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;

        /// <summary>Gaussianを横と縦の独立した畳み込みで評価する。</summary>
        private SvgFilterPixels Blur(double sx, double sy) => Convolve(sx, true).Convolve(sy, false);

        /// <summary>透明な外周を使って一方向のGaussianを評価する。</summary>
        private SvgFilterPixels Convolve(double sigma, bool horizontal)
        {
            if (sigma < 0.01) return this;
            int radius = (int)Math.Min(Math.Ceiling(sigma * 3), (horizontal ? width : height) * 2.0);
            var kernel = new double[radius * 2 + 1];
            double sum = 0;
            for (int k = -radius; k <= radius; k++) sum += kernel[k + radius] = Math.Exp(-k * (double)k / (2 * sigma * sigma));
            for (int k = 0; k < kernel.Length; k++) kernel[k] /= sum;
            var result = new SvgFilterPixels(width, height, linear);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int destination = (y * width + x) * 4;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int px = horizontal ? x + k : x;
                        int py = horizontal ? y : y + k;
                        if (px < 0 || px >= width || py < 0 || py >= height) continue;
                        int source = (py * width + px) * 4;
                        float weight = (float)kernel[k + radius];
                        for (int c = 0; c < 4; c++) result.pixels[destination + c] += pixels[source + c] * weight;
                    }
                }
            return result;
        }

        /// <summary>小数画素のoffsetを双線形補間する。</summary>
        private SvgFilterPixels Offset(double dx, double dy)
        {
            var result = new SvgFilterPixels(width, height, linear);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    double sx = x - dx, sy = y - dy;
                    int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                    for (int oy = 0; oy < 2; oy++)
                        for (int ox = 0; ox < 2; ox++)
                        {
                            int px = ix + ox, py = iy + oy;
                            if (px < 0 || px >= width || py < 0 || py >= height) continue;
                            float weight = (float)((ox == 0 ? 1 - (sx - ix) : sx - ix) * (oy == 0 ? 1 - (sy - iy) : sy - iy));
                            for (int c = 0; c < 4; c++) result.pixels[(y * width + x) * 4 + c] += pixels[(py * width + px) * 4 + c] * weight;
                        }
                }
            return result;
        }

        /// <summary>flood-colorとflood-opacityから一様色を作る。</summary>
        private SvgFilterPixels Flood(XElement primitive)
        {
            string text = (string)primitive.Attribute("flood-color") ?? "black";
            Color color;
            if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            {
                var values = SvgFilterDefinition.Values(text);
                double factor = text.Contains('%') ? 2.55 : 1;
                color = values.Length >= 3 ? Color.FromRgb((byte)Math.Clamp(values[0] * factor, 0, 255), (byte)Math.Clamp(values[1] * factor, 0, 255), (byte)Math.Clamp(values[2] * factor, 0, 255)) : Colors.Black;
            }
            else
            {
                try { color = (Color)ColorConverter.ConvertFromString(text); }
                catch (FormatException) { color = Colors.Black; }
            }
            float alpha = (float)(Math.Clamp(SvgFilterDefinition.Number((string)primitive.Attribute("flood-opacity"), 1), 0, 1) * color.A / 255);
            var components = new[] { color.R / 255.0, color.G / 255.0, color.B / 255.0 };
            var result = new SvgFilterPixels(width, height, linear);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                for (int c = 0; c < 3; c++) result.pixels[i + c] = (float)(linear ? ToLinear(components[c]) : components[c]) * alpha;
                result.pixels[i + 3] = alpha;
            }
            return result;
        }

        /// <summary>標準のsource-over合成を行う。</summary>
        private SvgFilterPixels Over(SvgFilterPixels destination) => Composite(destination, new XElement("feComposite"));

        /// <summary>Porter-Duffおよびarithmeticを乗算済み成分へ適用する。</summary>
        private SvgFilterPixels Composite(SvgFilterPixels destination, XElement primitive)
        {
            string operation = (string)primitive.Attribute("operator") ?? "over";
            double k1 = SvgFilterDefinition.Number((string)primitive.Attribute("k1")), k2 = SvgFilterDefinition.Number((string)primitive.Attribute("k2"));
            double k3 = SvgFilterDefinition.Number((string)primitive.Attribute("k3")), k4 = SvgFilterDefinition.Number((string)primitive.Attribute("k4"));
            var result = new SvgFilterPixels(width, height, linear);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                float sourceAlpha = pixels[i + 3], destinationAlpha = destination.pixels[i + 3];
                float fa = 1, fb = 1 - sourceAlpha;
                switch (operation)
                {
                    case "in": fa = destinationAlpha; fb = 0; break;
                    case "out": fa = 1 - destinationAlpha; fb = 0; break;
                    case "atop": fa = destinationAlpha; fb = 1 - sourceAlpha; break;
                    case "xor": fa = 1 - destinationAlpha; fb = 1 - sourceAlpha; break;
                }
                for (int c = 0; c < 4; c++)
                {
                    double a = pixels[i + c], b = destination.pixels[i + c];
                    result.pixels[i + c] = (float)Math.Clamp(operation == "arithmetic" ? k1 * a * b + k2 * a + k3 * b + k4 : a * fa + b * fb, 0, 1);
                }
                for (int c = 0; c < 3; c++) result.pixels[i + c] = Math.Min(result.pixels[i + c], result.pixels[i + 3]);
            }
            return result;
        }

        /// <summary>プリミティブの出力を指定領域へ制限する。</summary>
        private SvgFilterPixels Crop(Rect clip, Rect region, double scaleX, double scaleY)
        {
            var result = new SvgFilterPixels(width, height, linear);
            Array.Copy(pixels, result.pixels, pixels.Length);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (clip.IsEmpty || !clip.Contains(new Point(region.X + (x + 0.5) / scaleX, region.Y + (y + 0.5) / scaleY)))
                        Array.Clear(result.pixels, (y * width + x) * 4, 4);
            return result;
        }

        /// <summary>乗算済みRGBAをWPFのBGRA画像へ戻す。</summary>
        private BitmapSource ToBitmap()
        {
            var bytes = new byte[pixels.Length];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                bytes[i] = (byte)Math.Clamp(Math.Round(pixels[i + 2] * 255), 0, 255);
                bytes[i + 1] = (byte)Math.Clamp(Math.Round(pixels[i + 1] * 255), 0, 255);
                bytes[i + 2] = (byte)Math.Clamp(Math.Round(pixels[i] * 255), 0, 255);
                bytes[i + 3] = (byte)Math.Clamp(Math.Round(pixels[i + 3] * 255), 0, 255);
            }
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, bytes, width * 4);
            bitmap.Freeze();
            return bitmap;
        }
    }
}
