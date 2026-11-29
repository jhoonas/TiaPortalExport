// Node-link diagrams as SVG: the call chart, the connections of a block and the users of a
// DB. Boxes stand in columns (layers) and edges run from the right side of one box to the
// left side of another, as curves; an edge that spans several columns passes through each
// of them at its own height. The order in each column is chosen so that few edges cross
// (barycentre method: a box moves towards the average position of the boxes it is linked to).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TiaPortalExport.Docs
{
    // A picture the documents can show: FBD networks and node-link diagrams.
    interface ISvgPicture
    {
        string Svg(bool standalone);    // standalone: a .svg file with its own colours (Markdown)
    }

    class GraphNode
    {
        public string Title, Sub, Kind, Href;   // Kind: ob fb fc db idb tag more (+ " shared" / " self")
        public int Layer = -1;                  // -1: from the edges (longest path from the left)
        internal double W, H, X, Y;
        internal bool Dummy;
        internal double Pos;                    // order in its layer
        internal readonly List<GraphNode> Up = new List<GraphNode>(), Down = new List<GraphNode>();
        internal double Cy { get { return Y + H / 2; } }
    }

    class GraphEdge
    {
        public GraphNode From, To;
        public bool Dashed;
        public string Label;                    // e.g. "x3", written at the arrow
        internal readonly List<GraphNode> Via = new List<GraphNode>();
    }

    class GraphPicture : ISvgPicture
    {
        public string Body;
        public double Width, Height;
        public int Nodes, Edges;

        public string Svg(bool standalone)
        {
            var sb = new StringBuilder();
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" class=\"graph\" width=\"").Append(FbdDrawing.N(Width)).Append("\" height=\"")
              .Append(FbdDrawing.N(Height)).Append("\" viewBox=\"0 0 ").Append(FbdDrawing.N(Width)).Append(' ').Append(FbdDrawing.N(Height)).Append("\">");
            if (standalone)
                sb.Append("<style>").Append(GraphSvg.StandaloneCss).Append("</style><rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>");
            string body = Body;
            if (standalone) body = System.Text.RegularExpressions.Regex.Replace(body, "<a href=\"[^\"]*\">|</a>", "");   // links don't work in an image
            sb.Append(body).Append("</svg>");
            return sb.ToString();
        }
    }

    static class GraphSvg
    {
        const double CharW = 7.2, SmallW = 6.3, Pad = 10, ColGap = 64, VGap = 10, DummyH = 4, DummyGap = 4;

        public const string StandaloneCss =
            "text{font:12px Consolas,'Cascadia Mono','DejaVu Sans Mono',monospace;fill:#1f2328}.gs{font-size:10.5px;fill:#59636e}" +
            ".gt{font-weight:700}.ge{stroke:#8c959f;fill:none;stroke-width:1.2}.ge.d{stroke:#8250df;stroke-dasharray:5 3}" +
            ".ga{fill:#8c959f}.ga.d{fill:#8250df}.gl{font-size:10.5px;fill:#59636e}" +
            ".n{stroke-width:1.2}.ob{fill:#ddf4ff;stroke:#0969da}.fb{fill:#dafbe1;stroke:#1a7f37}.fc{fill:#fff8c5;stroke:#9a6700}" +
            ".db{fill:#fbefff;stroke:#8250df}.idb{fill:#fbefff;stroke:#a475f9}.tag{fill:#f6f8fa;stroke:#57606a}" +
            ".more{fill:#fff;stroke:#8c959f;stroke-dasharray:3 2}.shared{fill-opacity:.45}.self{stroke-width:2.6}.off{opacity:.55;stroke-dasharray:4 2}";

        public static GraphPicture Draw(IList<GraphNode> nodes, IList<GraphEdge> edges)
        {
            if (nodes.Count == 0) return null;
            foreach (GraphEdge e in edges) { e.From.Down.Add(e.To); e.To.Up.Add(e.From); }
            AssignLayers(nodes, edges);
            List<List<GraphNode>> layers = MakeLayers(nodes, edges);
            Order(layers);
            Size(nodes);
            Place(layers);
            return Paint(layers, nodes, edges);
        }

        // ------------------------------------------------------------------ layers

        // Longest path from the boxes without incoming edges; an edge that closes a loop is ignored.
        static void AssignLayers(IList<GraphNode> nodes, IList<GraphEdge> edges)
        {
            if (nodes.All(n => n.Layer >= 0)) return;
            var state = new Dictionary<GraphNode, int>();       // 1 visiting, 2 done
            Func<GraphNode, int> layer = null;
            layer = n =>
            {
                int s;
                if (state.TryGetValue(n, out s)) return s == 2 ? n.Layer : -1;    // -1: a loop, ignore this edge
                state[n] = 1;
                int l = n.Layer >= 0 ? n.Layer : 0;
                if (n.Layer < 0) foreach (GraphNode u in n.Up) l = Math.Max(l, layer(u) + 1);
                n.Layer = l;
                state[n] = 2;
                return l;
            };
            foreach (GraphNode n in nodes) layer(n);
        }

        // Layers as lists, with an invisible point in every layer that an edge passes.
        static List<List<GraphNode>> MakeLayers(IList<GraphNode> nodes, IList<GraphEdge> edges)
        {
            int max = nodes.Max(n => n.Layer);
            var layers = Enumerable.Range(0, max + 1).Select(i => new List<GraphNode>()).ToList();
            // first order: depth first from the left, children in edge order (an OB's calls stay in code order)
            var seen = new HashSet<GraphNode>();
            Action<GraphNode> visit = null;
            visit = n =>
            {
                if (!seen.Add(n)) return;
                layers[n.Layer].Add(n);
                foreach (GraphNode d in n.Down) visit(d);
            };
            foreach (GraphNode n in nodes.Where(n => n.Up.Count == 0)) visit(n);
            foreach (GraphNode n in nodes) visit(n);

            foreach (GraphEdge e in edges)
            {
                if (e.To.Layer <= e.From.Layer + 1) continue;
                e.From.Down.Remove(e.To);
                e.To.Up.Remove(e.From);
                GraphNode prev = e.From;
                for (int l = e.From.Layer + 1; l < e.To.Layer; l++)
                {
                    var d = new GraphNode { Dummy = true, Layer = l };
                    // next to the box it comes from, so that it starts in a sensible place
                    int at = layers[l].Count;
                    layers[l].Insert(at, d);
                    prev.Down.Add(d); d.Up.Add(prev);
                    e.Via.Add(d);
                    prev = d;
                }
                prev.Down.Add(e.To); e.To.Up.Add(prev);
            }
            for (int l = 0; l < layers.Count; l++)
                for (int i = 0; i < layers[l].Count; i++) layers[l][i].Pos = i;
            return layers;
        }

        // Barycentre sweeps, down and up; a stable sort keeps ties in their order.
        static void Order(List<List<GraphNode>> layers)
        {
            for (int pass = 0; pass < 8; pass++)
            {
                bool down = pass % 2 == 0;
                for (int k = 1; k < layers.Count; k++)
                {
                    int l = down ? k : layers.Count - 1 - k;
                    List<GraphNode> layer = layers[l];
                    var keyed = layer.Select((n, i) =>
                    {
                        List<GraphNode> near = down ? n.Up.Where(u => u.Layer == l - 1).ToList() : n.Down.Where(u => u.Layer == l + 1).ToList();
                        return new { Node = n, Key = near.Count > 0 ? near.Average(u => u.Pos) : n.Pos, Index = i };
                    }).OrderBy(x => x.Key).ThenBy(x => x.Index).Select(x => x.Node).ToList();
                    layer.Clear();
                    layer.AddRange(keyed);
                    for (int i = 0; i < layer.Count; i++) layer[i].Pos = i;
                }
            }
        }

        // ------------------------------------------------------------------ sizes and places

        static void Size(IList<GraphNode> nodes)
        {
            foreach (GraphNode n in nodes)
            {
                n.W = Math.Max(Math.Max((n.Title ?? "").Length * CharW, (n.Sub ?? "").Length * SmallW) + 18, 60);
                n.H = string.IsNullOrEmpty(n.Sub) ? 26 : 38;
            }
        }

        // The tallest column is stacked; the columns to its right and left follow, each box as
        // near as possible to the middle of the boxes it is linked to in the column already placed.
        static void Place(List<List<GraphNode>> layers)
        {
            foreach (GraphNode d in layers.SelectMany(l => l).Where(n => n.Dummy)) { d.W = 0; d.H = DummyH; }
            int anchor = Enumerable.Range(0, layers.Count).OrderByDescending(l => layers[l].Sum(n => n.H + VGap)).First();
            Fit(layers[anchor], layers[anchor].Select(n => 0.0).ToList());
            var placed = new HashSet<GraphNode>(layers[anchor]);
            for (int pass = 0; pass < 2; pass++)
            {
                var order = Enumerable.Range(anchor + 1, layers.Count - anchor - 1).Concat(Enumerable.Range(0, anchor).Reverse());
                foreach (int l in order)
                {
                    List<GraphNode> layer = layers[l];
                    var want = layer.Select(n =>
                    {
                        var near = n.Up.Concat(n.Down).Where(placed.Contains).ToList();
                        return near.Count > 0 ? near.Average(u => u.Cy) - n.H / 2 : double.NaN;
                    }).ToList();
                    // a box with no placed neighbour stays next to the box before it
                    for (int i = 0; i < want.Count; i++)
                        if (double.IsNaN(want[i])) want[i] = i > 0 ? want[i - 1] + layer[i - 1].H + VGap : (want.Any(w => !double.IsNaN(w)) ? want.First(w => !double.IsNaN(w)) : 0);
                    Fit(layer, want);
                    foreach (GraphNode n in layer) placed.Add(n);
                }
            }
            double top = layers.SelectMany(l => l).Min(n => n.Y);
            double x = Pad;
            foreach (List<GraphNode> layer in layers)
            {
                if (layer.Count == 0) continue;         // an empty column takes no room
                double w = layer.Max(n => n.W);
                foreach (GraphNode n in layer) { n.Y += Pad + 14 - top; n.X = x; }
                foreach (GraphNode d in layer.Where(n => n.Dummy)) d.W = w;     // an edge crosses the column straight
                x += w + ColGap;
            }
        }

        // Places the boxes of a column, in their order and without overlapping, as near as
        // possible to where they want to be (least squares). With o = the offsets of tightly
        // stacked boxes, y = o + t where t may only grow down the column: t is the isotonic
        // regression of (want - o), found by pooling adjacent violators.
        static void Fit(List<GraphNode> layer, List<double> want)
        {
            int n = layer.Count;
            if (n == 0) return;
            var o = new double[n];
            for (int i = 1; i < n; i++)
                o[i] = o[i - 1] + layer[i - 1].H + (layer[i].Dummy || layer[i - 1].Dummy ? DummyGap : VGap);
            var sums = new List<double>();
            var counts = new List<int>();
            for (int i = 0; i < n; i++)
            {
                sums.Add(want[i] - o[i]); counts.Add(1);
                while (sums.Count > 1 && sums[sums.Count - 2] / counts[counts.Count - 2] > sums[sums.Count - 1] / counts[counts.Count - 1])
                {
                    sums[sums.Count - 2] += sums[sums.Count - 1]; counts[counts.Count - 2] += counts[counts.Count - 1];
                    sums.RemoveAt(sums.Count - 1); counts.RemoveAt(counts.Count - 1);
                }
            }
            int k = 0;
            for (int b = 0; b < sums.Count; b++)
                for (int c = 0; c < counts[b]; c++, k++) layer[k].Y = o[k] + sums[b] / counts[b];
        }

        // ------------------------------------------------------------------ painting

        static GraphPicture Paint(List<List<GraphNode>> layers, IList<GraphNode> nodes, IList<GraphEdge> edges)
        {
            var sb = new StringBuilder();
            var lines = new StringBuilder();
            var dashed = new StringBuilder();
            var arrows = new StringBuilder();
            var arrowsDashed = new StringBuilder();
            var labels = new StringBuilder();
            foreach (GraphEdge e in edges)
            {
                StringBuilder path = e.Dashed ? dashed : lines;
                var points = new List<double[]>();
                points.Add(new[] { e.From.X + e.From.W, e.From.Cy });
                foreach (GraphNode d in e.Via) { points.Add(new[] { d.X, d.Cy }); points.Add(new[] { d.X + d.W, d.Cy }); }
                bool back = e.To.Layer <= e.From.Layer;
                points.Add(new[] { e.To.X, e.To.Cy });
                path.Append('M').Append(N(points[0][0])).Append(' ').Append(N(points[0][1]));
                for (int i = 1; i < points.Count; i++)
                {
                    double x1 = points[i - 1][0], y1 = points[i - 1][1], x2 = points[i][0], y2 = points[i][1];
                    bool straight = i % 2 == 0 && e.Via.Count > 0 && i < points.Count - 1;   // through a column
                    if (straight) { path.Append('H').Append(N(x2)); continue; }
                    double dx = back ? 60 : Math.Max(20, (x2 - x1) / 2);
                    path.Append('C').Append(N(x1 + dx)).Append(' ').Append(N(y1)).Append(',').Append(N(x2 - dx)).Append(' ').Append(N(y2))
                        .Append(',').Append(N(x2)).Append(' ').Append(N(y2));
                }
                double ax = e.To.X, ay = e.To.Cy;
                (e.Dashed ? arrowsDashed : arrows).Append('M').Append(N(ax)).Append(' ').Append(N(ay)).Append("l-8 -4v8z");
                if (!string.IsNullOrEmpty(e.Label))
                    labels.Append("<text class=\"gl\" x=\"").Append(N(ax - 10)).Append("\" y=\"").Append(N(ay - 5)).Append("\" text-anchor=\"end\">")
                          .Append(Esc(e.Label)).Append("</text>");
            }
            if (lines.Length > 0) sb.Append("<path class=\"ge\" d=\"").Append(lines).Append("\"/>");
            if (dashed.Length > 0) sb.Append("<path class=\"ge d\" d=\"").Append(dashed).Append("\"/>");
            if (arrows.Length > 0) sb.Append("<path class=\"ga\" d=\"").Append(arrows).Append("\"/>");
            if (arrowsDashed.Length > 0) sb.Append("<path class=\"ga d\" d=\"").Append(arrowsDashed).Append("\"/>");
            sb.Append(labels);

            foreach (GraphNode n in nodes)
            {
                if (n.Href != null) sb.Append("<a href=\"").Append(Esc(n.Href)).Append("\">");
                if (n.Kind.Contains("group"))       // a stack of cards: several blocks in one box
                    sb.Append("<rect class=\"n ").Append(Esc(n.Kind)).Append("\" x=\"").Append(N(n.X + 4)).Append("\" y=\"").Append(N(n.Y + 4))
                      .Append("\" width=\"").Append(N(n.W)).Append("\" height=\"").Append(N(n.H)).Append("\" rx=\"5\"/>");
                sb.Append("<rect class=\"n ").Append(Esc(n.Kind)).Append("\" x=\"").Append(N(n.X)).Append("\" y=\"").Append(N(n.Y))
                  .Append("\" width=\"").Append(N(n.W)).Append("\" height=\"").Append(N(n.H)).Append("\" rx=\"5\"/>");
                double ty = n.Y + (string.IsNullOrEmpty(n.Sub) ? 17 : 29);
                if (!string.IsNullOrEmpty(n.Sub))
                    sb.Append("<text class=\"gs\" x=\"").Append(N(n.X + 9)).Append("\" y=\"").Append(N(n.Y + 14)).Append("\">").Append(Esc(n.Sub)).Append("</text>");
                sb.Append("<text class=\"gt\" x=\"").Append(N(n.X + 9)).Append("\" y=\"").Append(N(ty)).Append("\">").Append(Esc(n.Title)).Append("</text>");
                if (n.Href != null) sb.Append("</a>");
            }

            var all = layers.SelectMany(l => l).ToList();
            return new GraphPicture
            {
                Body = sb.ToString(),
                Width = all.Max(n => n.X + n.W) + Pad,
                Height = all.Max(n => n.Y + n.H) + Pad,
                Nodes = nodes.Count,
                Edges = edges.Count,
            };
        }

        static string N(double v) { return FbdDrawing.N(v); }

        static string Esc(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
