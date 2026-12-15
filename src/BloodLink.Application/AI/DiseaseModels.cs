using System.ComponentModel.DataAnnotations;
using System.Globalization;
using BloodLink.Domain.Enums;

namespace BloodLink.Application.AI;

public class AnemiaInput
{
    /// <summary>true for female. Normal haemoglobin ranges differ by sex.</summary>
    public bool IsFemale { get; set; }
    [Range(3, 25)] public double Hemoglobin { get; set; } = 13.5;
    [Range(10, 40)] public double Mch { get; set; } = 27;
    [Range(20, 40)] public double Mchc { get; set; } = 33;
    [Range(50, 120)] public double Mcv { get; set; } = 88;

    public double[] ToFeatures() => [IsFemale ? 1 : 0, Hemoglobin, Mch, Mchc, Mcv];
}

public class DiabetesInput
{
    [Range(0, 20)] public double Pregnancies { get; set; }
    [Range(40, 400)] public double Glucose { get; set; } = 110;
    [Range(30, 160)] public double BloodPressure { get; set; } = 72;
    [Range(10, 70)] public double Bmi { get; set; } = 25;
    [Range(10, 100)] public double Age { get; set; } = 30;

    public double[] ToFeatures() => [Pregnancies, Glucose, BloodPressure, Bmi, Age];
}

public record RiskFactor(string Feature, double Contribution);

public record DiseasePredictionDto(
    Disease Disease, double Probability, string RiskLevel, List<RiskFactor> Factors, string Advice, string DonationNote, ModelMetrics Metrics);

public record DiseaseModelInfo(Disease Disease, string Title, string Dataset, string[] Features, ModelMetrics Metrics);

/// <summary>
/// Trains BloodLink's two disease models once per process from the CSV datasets embedded in this assembly:
/// anaemia from a complete blood count (CBC) and type-2 diabetes from basic clinical measurements.
/// </summary>
public sealed class DiseaseModelRegistry
{
    private readonly Lazy<(LogisticRegression Model, ModelMetrics Metrics)> _anemia;
    private readonly Lazy<(LogisticRegression Model, ModelMetrics Metrics)> _diabetes;

    public static readonly string[] AnemiaFeatures = ["Female", "Hemoglobin", "MCH", "MCHC", "MCV"];
    public static readonly string[] DiabetesFeatures = ["Pregnancies", "Glucose", "BloodPressure", "BMI", "Age"];

    public DiseaseModelRegistry()
    {
        _anemia = new(() => Train(AnemiaFeatures, LoadAnemia()));
        _diabetes = new(() => Train(DiabetesFeatures, LoadDiabetes()));
    }

    public (LogisticRegression Model, ModelMetrics Metrics) Get(Disease d) => d switch
    {
        Disease.Anemia => _anemia.Value,
        Disease.Diabetes => _diabetes.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(d))
    };

    public IReadOnlyList<DiseaseModelInfo> Describe() =>
    [
        new(Disease.Anemia, "Anaemia (CBC)", "1,421 CBC records: sex, haemoglobin, MCH, MCHC, MCV", AnemiaFeatures, Get(Disease.Anemia).Metrics),
        new(Disease.Diabetes, "Type-2 diabetes", "768 records of the Pima Indians Diabetes dataset (NIDDK)", DiabetesFeatures, Get(Disease.Diabetes).Metrics),
    ];

    private static (LogisticRegression, ModelMetrics) Train(string[] features, List<(double[] X, int Y)> rows)
    {
        var (train, test) = LogisticRegression.Split(rows);
        var model = new LogisticRegression(features);
        model.Fit(train.Select(r => r.X).ToList(), train.Select(r => r.Y).ToList());
        var metrics = model.Evaluate(test.Select(r => r.X).ToList(), test.Select(r => r.Y).ToList(), train.Count);
        return (model, metrics);
    }

    internal static List<(double[] X, int Y)> LoadAnemia() =>
        ReadCsv("anemia.csv").Select(c => (new[] { c[0], c[1], c[2], c[3], c[4] }, (int)c[5])).ToList();

    internal static List<(double[] X, int Y)> LoadDiabetes()
    {
        // Columns: Pregnancies, Glucose, BloodPressure, SkinThickness, Insulin, BMI, DPF, Age, Outcome.
        var raw = ReadCsv("diabetes.csv");
        // Zeros in glucose, blood pressure and BMI mean "not measured": replace them with the median of real values.
        double Median(int col)
        {
            var v = raw.Select(r => r[col]).Where(x => x > 0).OrderBy(x => x).ToList();
            return v[v.Count / 2];
        }
        double mg = Median(1), mbp = Median(2), mbmi = Median(5);
        return raw.Select(r => (new[] { r[0], r[1] > 0 ? r[1] : mg, r[2] > 0 ? r[2] : mbp, r[5] > 0 ? r[5] : mbmi, r[7] }, (int)r[8])).ToList();
    }

    private static List<double[]> ReadCsv(string name)
    {
        var asm = typeof(DiseaseModelRegistry).Assembly;
        var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith(name, StringComparison.OrdinalIgnoreCase));
        using var stream = asm.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var rows = new List<double[]>();
        reader.ReadLine(); // header
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            rows.Add(line.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray());
        }
        return rows;
    }
}
