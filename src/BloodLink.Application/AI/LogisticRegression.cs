namespace BloodLink.Application.AI;

/// <summary>Quality of a trained model, measured on a held-out test split it never saw while training.</summary>
public record ModelMetrics(int TrainRows, int TestRows, double Accuracy, double Precision, double Recall, double F1, double Auc);

/// <summary>
/// Binary logistic regression written from scratch (no ML library), trained with full-batch gradient descent and
/// L2 regularisation on z-score standardised features. This is BloodLink's own custom-trained model.
/// </summary>
public sealed class LogisticRegression
{
    public string[] FeatureNames { get; }
    public double[] Weights { get; private set; }
    public double Bias { get; private set; }
    public double[] Means { get; private set; }
    public double[] StdDevs { get; private set; }

    public LogisticRegression(string[] featureNames)
    {
        FeatureNames = featureNames;
        Weights = new double[featureNames.Length];
        Means = new double[featureNames.Length];
        StdDevs = Enumerable.Repeat(1.0, featureNames.Length).ToArray();
    }

    public void Fit(IReadOnlyList<double[]> x, IReadOnlyList<int> y, int epochs = 3000, double learningRate = 0.1, double l2 = 0.001)
    {
        if (x.Count == 0 || x.Count != y.Count) throw new ArgumentException("Training data is empty or mismatched.");
        int n = x.Count, m = FeatureNames.Length;

        for (int j = 0; j < m; j++)
        {
            Means[j] = x.Average(r => r[j]);
            var variance = x.Average(r => (r[j] - Means[j]) * (r[j] - Means[j]));
            StdDevs[j] = variance > 1e-12 ? Math.Sqrt(variance) : 1.0;
        }

        var z = x.Select(Standardise).ToArray();
        Weights = new double[m];
        Bias = 0;

        for (int epoch = 0; epoch < epochs; epoch++)
        {
            var gradW = new double[m];
            double gradB = 0;
            for (int i = 0; i < n; i++)
            {
                var err = Sigmoid(Dot(z[i])) - y[i];
                for (int j = 0; j < m; j++) gradW[j] += err * z[i][j];
                gradB += err;
            }
            for (int j = 0; j < m; j++) Weights[j] -= learningRate * (gradW[j] / n + l2 * Weights[j]);
            Bias -= learningRate * gradB / n;
        }
    }

    public double PredictProbability(double[] features) => Sigmoid(Dot(Standardise(features)));

    /// <summary>How much each feature pushed this prediction up (positive) or down (negative), in log-odds.</summary>
    public IReadOnlyList<(string Feature, double Contribution)> Explain(double[] features)
    {
        var z = Standardise(features);
        return FeatureNames.Select((f, j) => (f, Weights[j] * z[j])).OrderByDescending(t => Math.Abs(t.Item2)).ToList();
    }

    public ModelMetrics Evaluate(IReadOnlyList<double[]> x, IReadOnlyList<int> y, int trainRows, double threshold = 0.5)
    {
        int tp = 0, fp = 0, tn = 0, fn = 0;
        var scores = new List<(double P, int Y)>(x.Count);
        for (int i = 0; i < x.Count; i++)
        {
            var p = PredictProbability(x[i]);
            scores.Add((p, y[i]));
            var predicted = p >= threshold ? 1 : 0;
            if (predicted == 1 && y[i] == 1) tp++;
            else if (predicted == 1) fp++;
            else if (y[i] == 0) tn++;
            else fn++;
        }
        double precision = tp + fp == 0 ? 0 : (double)tp / (tp + fp);
        double recall = tp + fn == 0 ? 0 : (double)tp / (tp + fn);
        double f1 = precision + recall == 0 ? 0 : 2 * precision * recall / (precision + recall);
        return new ModelMetrics(trainRows, x.Count, (double)(tp + tn) / Math.Max(1, x.Count), precision, recall, f1, Auc(scores));
    }

    /// <summary>Area under the ROC curve (probability a random positive scores above a random negative).</summary>
    public static double Auc(IReadOnlyList<(double P, int Y)> scores)
    {
        var pos = scores.Where(s => s.Y == 1).Select(s => s.P).ToList();
        var neg = scores.Where(s => s.Y == 0).Select(s => s.P).ToList();
        if (pos.Count == 0 || neg.Count == 0) return 0.5;
        double wins = 0;
        foreach (var p in pos)
            foreach (var q in neg)
                wins += p > q ? 1 : p == q ? 0.5 : 0;
        return wins / (pos.Count * (double)neg.Count);
    }

    /// <summary>Deterministic shuffled split so the reported accuracy is the same on every start.</summary>
    public static (List<T> Train, List<T> Test) Split<T>(IReadOnlyList<T> rows, double testShare = 0.2, int seed = 42)
    {
        var rng = new Random(seed);
        var shuffled = rows.OrderBy(_ => rng.Next()).ToList();
        var testCount = (int)Math.Round(rows.Count * testShare);
        return (shuffled.Skip(testCount).ToList(), shuffled.Take(testCount).ToList());
    }

    private double[] Standardise(double[] r)
    {
        var z = new double[r.Length];
        for (int j = 0; j < r.Length; j++) z[j] = (r[j] - Means[j]) / StdDevs[j];
        return z;
    }

    private double Dot(double[] z)
    {
        double s = Bias;
        for (int j = 0; j < z.Length; j++) s += Weights[j] * z[j];
        return s;
    }

    private static double Sigmoid(double v) => 1.0 / (1.0 + Math.Exp(-v));
}
