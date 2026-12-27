namespace Kiyas.Core;

/// <summary>
/// SSIMULACRA 2.1: algıya dayalı görüntü kalitesi puanı (100 = ayırt edilemez, 90 çok yüksek, 70 yüksek, 50 orta, 30 düşük).
/// Cloudinary'nin yönteminin (BSD) C# yazımı; sonuçlar ssimulacra2 0.5.1 ile karşılaştırılarak doğrulandı.
/// </summary>
public static class Ssimulacra2
{
    /// <summary>Girdi: sRGB kodlu, [0,1] aralığında üç düzlem (R, G, B).</summary>
    public static double Score(float[][] a, float[][] b, int width, int height, CancellationToken cancel = default)
    {
        if (width < 8 || height < 8) throw new MediaException("Görüntü bu ölçüm için çok küçük");
        var one = Linear(a, width, height);
        var two = Linear(b, width, height);
        var scales = new List<double[]>();
        for (var scale = 0; scale < 6; scale++)
        {
            if (width < 8 || height < 8) break;
            cancel.ThrowIfCancellationRequested();
            if (scale > 0)
            {
                one = Halve(one, width, height);
                two = Halve(two, width, height);
                width = (width + 1) / 2;
                height = (height + 1) / 2;
            }

            scales.Add(Compare(ToXyb(one, width, height), ToXyb(two, width, height), width, height));
        }

        return Combine(scales);
    }

    private static float[][] Linear(float[][] rgb, int width, int height)
    {
        var result = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            var from = rgb[c];
            var to = result[c] = new float[width * height];
            Parallel.For(0, height, y =>
            {
                for (int i = y * width, end = i + width; i < end; i++)
                    to[i] = from[i] < 12.92f * 0.0030412825f ? from[i] / 12.92f : MathF.Pow((from[i] + 0.0550107f) / 1.0550107f, 2.4f);
            });
        }

        return result;
    }

    private static float[][] Halve(float[][] planes, int width, int height)
    {
        int w = (width + 1) / 2, h = (height + 1) / 2;
        var result = new float[3][];
        for (var c = 0; c < 3; c++)
        {
            var from = planes[c];
            var to = result[c] = new float[w * h];
            Parallel.For(0, h, y =>
            {
                int r0 = y * 2 * width, r1 = Math.Min(y * 2 + 1, height - 1) * width;
                for (var x = 0; x < w; x++)
                {
                    int x0 = x * 2, x1 = Math.Min(x0 + 1, width - 1);
                    to[y * w + x] = (from[r0 + x0] + from[r0 + x1] + from[r1 + x0] + from[r1 + x1]) * 0.25f;
                }
            });
        }

        return result;
    }

    private static float[][] ToXyb(float[][] rgb, int width, int height)
    {
        const float bias = 0.0037930734f;
        const float m00 = 0.30f, m02 = 0.078f, m01 = 1 - m02 - m00, m10 = 0.23f, m12 = 0.078f, m11 = 1 - m12 - m10, m20 = 0.24342269f, m21 = 0.20476745f, m22 = 1 - m20 - m21;
        var root = MathF.Cbrt(bias);
        float[] r = rgb[0], g = rgb[1], b = rgb[2];
        float[] outX = new float[width * height], outY = new float[width * height], outB = new float[width * height];
        Parallel.For(0, height, y =>
        {
            for (int i = y * width, end = i + width; i < end; i++)
            {
                var l = MathF.Cbrt(Math.Max(0, m00 * r[i] + m01 * g[i] + m02 * b[i] + bias)) - root;
                var m = MathF.Cbrt(Math.Max(0, m10 * r[i] + m11 * g[i] + m12 * b[i] + bias)) - root;
                var s = MathF.Cbrt(Math.Max(0, m20 * r[i] + m21 * g[i] + m22 * b[i] + bias)) - root;
                float vx = 0.5f * (l - m), vy = 0.5f * (l + m);
                outX[i] = vx * 14 + 0.42f;
                outY[i] = vy + 0.01f;
                outB[i] = s - vy + 0.55f;
            }
        });
        return [outX, outY, outB];
    }

    /// <summary>Kanal başına 6 değer: ssim, kenar kusuru, ayrıntı kaybı; önce ortalama, sonra 4. kuvvet ortalaması.</summary>
    private static double[] Compare(float[][] a, float[][] b, int width, int height)
    {
        var result = new double[18];
        var product = new float[width * height];
        var middle = new float[width * height];
        float[] Blur(float[] input) => Gaussian.Blur(input, middle, width, height);
        float[] BlurProduct(float[] p, float[] q)
        {
            Parallel.For(0, height, y => { for (int i = y * width, end = i + width; i < end; i++) product[i] = p[i] * q[i]; });
            return Blur(product);
        }

        for (var c = 0; c < 3; c++)
        {
            float[] p1 = a[c], p2 = b[c];
            float[] s11 = BlurProduct(p1, p1), s22 = BlurProduct(p2, p2), s12 = BlurProduct(p1, p2), mu1 = Blur(p1), mu2 = Blur(p2);
            var rows = new double[height][];
            Parallel.For(0, height, y =>
            {
                double d1 = 0, d4 = 0, e1 = 0, e4 = 0, l1 = 0, l4 = 0;
                for (int i = y * width, end = i + width; i < end; i++)
                {
                    float m1 = mu1[i], m2 = mu2[i], diff = m1 - m2;
                    var numM = 1 - diff * diff;
                    var numS = 2 * (s12[i] - m1 * m2) + 0.0009f;
                    var den = s11[i] - m1 * m1 + (s22[i] - m2 * m2) + 0.0009f;
                    var d = Math.Max(0, 1.0 - (double)(numM * numS / den));
                    d1 += d;
                    d4 += d * d * d * d;
                    var edge = (1.0 + Math.Abs(p2[i] - m2)) / (1.0 + Math.Abs(p1[i] - m1)) - 1;
                    double more = Math.Max(0, edge), less = Math.Max(0, -edge);
                    e1 += more;
                    e4 += more * more * more * more;
                    l1 += less;
                    l4 += less * less * less * less;
                }

                rows[y] = [d1, e1, l1, d4, e4, l4];
            });
            double n = (double)width * height;
            for (var k = 0; k < 6; k++)
            {
                var mean = rows.Sum(r => r[k]) / n;
                result[c * 6 + k] = k < 3 ? mean : Math.Sqrt(Math.Sqrt(mean));
            }
        }

        return result;
    }

    private static double Combine(List<double[]> scales)
    {
        double sum = 0;
        var i = 0;
        for (var c = 0; c < 3; c++)
            foreach (var scale in scales)
                for (var k = 0; k < 6; k++)
                    sum += Weights[i++] * Math.Abs(scale[c * 6 + k]);
        sum *= 0.9562382616834844;
        sum = 6.248496625763138e-5 * sum * sum * sum + 2.326765642916932 * sum - 0.020884521182843837 * sum * sum;
        return sum > 0 ? 100 - 10 * Math.Pow(sum, 0.6276336467831387) : 100;
    }

    private static readonly double[] Weights =
    [
        0.0, 0.0007376606707406586, 0.0, 0.0, 0.0007793481682867309, 0.0,
        0.0, 0.0004371155730107379, 0.0, 1.1041726426657346, 0.00066284834129271, 0.00015231632783718752,
        0.0, 0.0016406437456599754, 0.0, 1.8422455520539298, 11.441172603757666, 0.0,
        0.0007989109436015163, 0.000176816438078653, 0.0, 1.8787594979546387, 10.94906990605142, 0.0,
        0.0007289346991508072, 0.9677937080626833, 0.0, 0.00014003424285435884, 0.9981766977854967, 0.00031949755934435053,
        0.0004550992113792063, 0.0, 0.0, 0.0013648766163243398, 0.0, 0.0,
        0.0, 0.0, 0.0, 7.466890328078848, 0.0, 17.445833984131262,
        0.0006235601634041466, 0.0, 0.0, 6.683678146179332, 0.00037724407979611296, 1.027889937768264,
        225.20515300849274, 0.0, 0.0, 19.213238186143016, 0.0011401524586618361, 0.001237755635509985,
        176.39317598450694, 0.0, 0.0, 24.43300999870476, 0.28520802612117757, 0.0004485436923833408,
        0.0, 0.0, 0.0, 34.77906344483772, 44.835625328877896, 0.0,
        0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
        0.0, 0.0008680556573291698, 0.0, 0.0, 0.0, 0.0,
        0.0, 0.0005313191874358747, 0.0, 0.00016533814161379112, 0.0, 0.0,
        0.0, 0.0, 0.0, 0.0004179171803251336, 0.0017290828234722833, 0.0,
        0.0020827005846636437, 0.0, 0.0, 8.826982764996862, 23.19243343998926, 0.0,
        95.1080498811086, 0.9863978034400682, 0.9834382792465353, 0.0012286405048278493, 171.2667255897307, 0.9807858872435379,
        0.0, 0.0, 0.0, 0.0005130064588990679, 0.0, 0.00010854057858411537,
    ];

    /// <summary>Özyinelemeli Gauss (sigma 1,5; yarıçap 5): JPEG XL'deki üç terimli kosinüs yaklaşımı.</summary>
    private static class Gaussian
    {
        private const double Sigma = 1.5;
        private static readonly int Radius = (int)Math.Round(3.2795 * Sigma + 0.2546);
        private static readonly float[] In = new float[3], Previous = new float[3];

        static Gaussian()
        {
            double r = Radius, step = Math.PI / (2 * r);
            double[] w = [step, 3 * step, 5 * step];
            double[] p = [1 / Math.Tan(0.5 * w[0]), -1 / Math.Tan(0.5 * w[1]), 1 / Math.Tan(0.5 * w[2])];
            double[] q = [p[0] * p[0] / Math.Sin(w[0]), -p[1] * p[1] / Math.Sin(w[1]), p[2] * p[2] / Math.Sin(w[2])];
            var rho = w.Select(o => Math.Exp(-0.5 * Sigma * Sigma * o * o) / r).ToArray();
            double d13 = p[0] * q[1] - q[0] * p[1], d35 = p[1] * q[2] - q[1] * p[2], d51 = p[2] * q[0] - q[2] * p[0];
            double z15 = d35 / d13, z35 = d51 / d13;
            var beta = Solve([[p[0], p[1], p[2]], [q[0], q[1], q[2]], [z15, z35, 1]], [1, r * r - Sigma * Sigma, z15 * rho[0] + z35 * rho[1] + rho[2]]);
            for (var i = 0; i < 3; i++)
            {
                In[i] = (float)(-beta[i] * Math.Cos(w[i] * (r + 1)));
                Previous[i] = (float)(2 * Math.Cos(w[i]));
            }
        }

        private static double[] Solve(double[][] m, double[] v)
        {
            double Det(double[] a, double[] b, double[] c) => a[0] * (b[1] * c[2] - b[2] * c[1]) - a[1] * (b[0] * c[2] - b[2] * c[0]) + a[2] * (b[0] * c[1] - b[1] * c[0]);
            var all = Det(m[0], m[1], m[2]);
            return [.. Enumerable.Range(0, 3).Select(k =>
            {
                var rows = m.Select((row, i) => row.Select((x, j) => j == k ? v[i] : x).ToArray()).ToArray();
                return Det(rows[0], rows[1], rows[2]) / all;
            })];
        }

        public static float[] Blur(float[] input, float[] middle, int width, int height)
        {
            Parallel.For(0, height, y => Row(input.AsSpan(y * width, width), middle.AsSpan(y * width, width)));
            var result = new float[width * height];
            const int block = 64;
            Parallel.For(0, (width + block - 1) / block, b => Columns(middle, result, b * block, Math.Min(block, width - b * block), width, height));
            return result;
        }

        private static void Row(ReadOnlySpan<float> input, Span<float> output)
        {
            float a1 = 0, a3 = 0, a5 = 0, b1 = 0, b3 = 0, b5 = 0;
            float i1 = In[0], i3 = In[1], i5 = In[2], p1 = Previous[0], p3 = Previous[1], p5 = Previous[2];
            for (var n = 1 - Radius; n < output.Length; n++)
            {
                int left = n - Radius - 1, right = n + Radius - 1;
                var sum = (left >= 0 ? input[left] : 0) + (right < input.Length ? input[right] : 0);
                float o1 = sum * i1 + p1 * a1 - b1, o3 = sum * i3 + p3 * a3 - b3, o5 = sum * i5 + p5 * a5 - b5;
                b1 = a1; b3 = a3; b5 = a5;
                a1 = o1; a3 = o3; a5 = o5;
                if (n >= 0) output[n] = o1 + o3 + o5;
            }
        }

        private static void Columns(float[] input, float[] output, int x, int count, int width, int height)
        {
            var zero = new float[count];
            float[] a = new float[3 * count], b = new float[3 * count];
            float i1 = In[0], i3 = In[1], i5 = In[2], p1 = Previous[0], p3 = Previous[1], p5 = Previous[2];
            var unused = new float[count];
            for (var n = 1 - Radius; n < height; n++)
            {
                int top = n - Radius - 1, bottom = n + Radius - 1;
                ReadOnlySpan<float> u = top >= 0 ? input.AsSpan(top * width + x, count) : zero, d = bottom < height ? input.AsSpan(bottom * width + x, count) : zero;
                Span<float> to = n >= 0 ? output.AsSpan(n * width + x, count) : unused;
                Span<float> a1 = a.AsSpan(0, count), a3 = a.AsSpan(count, count), a5 = a.AsSpan(2 * count, count);
                Span<float> b1 = b.AsSpan(0, count), b3 = b.AsSpan(count, count), b5 = b.AsSpan(2 * count, count);
                // Yeni değer, iki önceki değerin yerine yazılır; sonra iki dizi yer değiştirir.
                var i = 0;
                if (System.Numerics.Vector.IsHardwareAccelerated)
                {
                    var step = System.Numerics.Vector<float>.Count;
                    for (; i <= count - step; i += step)
                    {
                        var sum = new System.Numerics.Vector<float>(u[i..]) + new System.Numerics.Vector<float>(d[i..]);
                        var o1 = sum * i1 + new System.Numerics.Vector<float>(a1[i..]) * p1 - new System.Numerics.Vector<float>(b1[i..]);
                        var o3 = sum * i3 + new System.Numerics.Vector<float>(a3[i..]) * p3 - new System.Numerics.Vector<float>(b3[i..]);
                        var o5 = sum * i5 + new System.Numerics.Vector<float>(a5[i..]) * p5 - new System.Numerics.Vector<float>(b5[i..]);
                        o1.CopyTo(b1[i..]);
                        o3.CopyTo(b3[i..]);
                        o5.CopyTo(b5[i..]);
                        (o1 + o3 + o5).CopyTo(to[i..]);
                    }
                }

                for (; i < count; i++)
                {
                    var sum = u[i] + d[i];
                    float o1 = sum * i1 + a1[i] * p1 - b1[i], o3 = sum * i3 + a3[i] * p3 - b3[i], o5 = sum * i5 + a5[i] * p5 - b5[i];
                    b1[i] = o1; b3[i] = o3; b5[i] = o5;
                    to[i] = o1 + o3 + o5;
                }

                (a, b) = (b, a);
            }
        }
    }
}
