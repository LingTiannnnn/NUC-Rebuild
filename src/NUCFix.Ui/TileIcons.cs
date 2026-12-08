using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NUCFix.Ui
{
    internal static class TileIcons
    {
        private const double Size = 44;
        private const double ViewBox = 256;

        // Traced from LOGO/FinalV1/function icons (black and white variants share the geometry and
        // differ only in fill): the outer subpath is the rounded tile, inner subpaths knock the
        // glyph out of it under EvenOdd, so the card color shows through.
        private static readonly Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            {
                "performance",
                @"M80 32 H176 A48 48 0 0 1 224 80 V176 A48 48 0 0 1 176 224 H80 A48 48 0 0 1 32 176 V80 A48 48 0 0 1 80 32 Z
                M79.00 178.50 A70 70 0 1 1 178.00 178.50 L162.44 162.94 A48 48 0 1 0 94.56 162.94 Z
                M126.11 113.89 L158.91 98.59 L143.61 131.39 Z"
            },
            {
                "fan",
                @"M80 32 H176 A48 48 0 0 1 224 80 V176 A48 48 0 0 1 176 224 H80 A48 48 0 0 1 32 176 V80 A48 48 0 0 1 80 32 Z
                M188.41 110.11 A63.000 63.000 0 0 1 188.41 145.89 L158.35 129.32 A30.375 30.375 0 0 0 154.17 112.58 Z
                M173.70 171.37 A63.000 63.000 0 0 1 142.71 189.26 L142.03 154.94 A30.375 30.375 0 0 0 154.44 142.96 Z
                M113.29 189.26 A63.000 63.000 0 0 1 82.30 171.37 L111.68 153.62 A30.375 30.375 0 0 0 128.27 158.37 Z
                M67.59 145.89 A63.000 63.000 0 0 1 67.59 110.11 L97.65 126.68 A30.375 30.375 0 0 0 101.83 143.42 Z
                M82.30 84.63 A63.000 63.000 0 0 1 113.29 66.74 L113.97 101.06 A30.375 30.375 0 0 0 101.56 113.04 Z
                M142.71 66.74 A63.000 63.000 0 0 1 173.70 84.63 L144.32 102.38 A30.375 30.375 0 0 0 127.73 97.63 Z
                M111.125 128 A16.875 16.875 0 1 0 144.875 128 A16.875 16.875 0 1 0 111.125 128 Z"
            },
            {
                "lighting",
                @"M80 32 H176 A48 48 0 0 1 224 80 V176 A48 48 0 0 1 176 224 H80 A48 48 0 0 1 32 176 V80 A48 48 0 0 1 80 32 Z
                M90 108 A38 38 0 1 0 166 108 A38 38 0 1 0 90 108 Z
                M110 154 H146 A6 6 0 0 1 146 166 H110 A6 6 0 0 1 110 154 Z
                M123.33 174 H132.67 A6 6 0 0 1 132.67 186 H123.33 A6 6 0 0 1 123.33 174 Z"
            },
            {
                "shortcuts",
                @"M80 32 H176 A48 48 0 0 1 224 80 V176 A48 48 0 0 1 176 224 H80 A48 48 0 0 1 32 176 V80 A48 48 0 0 1 80 32 Z
                M88.8 99.2 H167.2 A28.8 28.8 0 0 1 167.2 156.8 H88.8 A28.8 28.8 0 0 1 88.8 99.2 Z
                M146 128 A18 18 0 1 0 182 128 A18 18 0 1 0 146 128 Z"
            },
            {
                "display",
                @"M80 32 H176 A48 48 0 0 1 224 80 V176 A48 48 0 0 1 176 224 H80 A48 48 0 0 1 32 176 V80 A48 48 0 0 1 80 32 Z
                M77 72 H179 A13 13 0 0 1 192 85 V143 A13 13 0 0 1 179 156 H77 A13 13 0 0 1 64 143 V85 A13 13 0 0 1 77 72 Z
                M85 88 H171 A5 5 0 0 1 176 93 V135 A5 5 0 0 1 171 140 H85 A5 5 0 0 1 80 135 V93 A5 5 0 0 1 85 88 Z
                M120 156 H136 V170 H120 Z
                M110 170 H146 A5 5 0 0 1 151 175 V179 A5 5 0 0 1 146 184 H110 A5 5 0 0 1 105 179 V175 A5 5 0 0 1 110 170 Z"
            },
            {
                "battery",
                @"M80 32 H176 A48 48 0 0 1 224 80 V176 A48 48 0 0 1 176 224 H80 A48 48 0 0 1 32 176 V80 A48 48 0 0 1 80 32 Z
                M83 94 H173 A14 14 0 0 1 187 108 V148 A14 14 0 0 1 173 162 H83 A14 14 0 0 1 69 148 V108 A14 14 0 0 1 83 94 Z
                M91 110 H165 A6 6 0 0 1 171 116 V140 A6 6 0 0 1 165 146 H91 A6 6 0 0 1 85 140 V116 A6 6 0 0 1 91 110 Z
                M187 116 H192 A4 4 0 0 1 196 120 V136 A4 4 0 0 1 192 140 H187 Z"
            }
        };

        private static readonly Dictionary<string, Geometry> Shapes = BuildShapes();

        private static Dictionary<string, Geometry> BuildShapes()
        {
            Dictionary<string, Geometry> shapes = new Dictionary<string, Geometry>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> entry in Data)
            {
                // Keep the viewBox margin: the tile occupies 32..224 of 256, so scale the whole
                // canvas rather than stretching the geometry bounds to the element size.
                PathGeometry geometry = PathGeometry.CreateFromGeometry(Geometry.Parse(entry.Value));
                geometry.Transform = new ScaleTransform(Size / ViewBox, Size / ViewBox);
                shapes[entry.Key] = geometry;
            }
            return shapes;
        }

        public static Path Create(string key)
        {
            Path path = new Path();
            path.Data = Shapes[key];
            path.Fill = Theme.IconMark;
            path.Stretch = Stretch.None;
            path.Width = Size;
            path.Height = Size;
            path.HorizontalAlignment = HorizontalAlignment.Left;
            path.VerticalAlignment = VerticalAlignment.Top;
            // The path keeps the SVG's 12.5% safety inset, so pull the element back by the same
            // amount to put the tile edge on the content's top-left corner instead of inside it.
            path.Margin = new Thickness(-Size * 32 / ViewBox, -Size * 32 / ViewBox, 0, 0);
            return path;
        }
    }
}
