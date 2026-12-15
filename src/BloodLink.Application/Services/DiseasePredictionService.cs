using System.Text.Json;
using BloodLink.Application.Abstractions;
using BloodLink.Application.AI;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

/// <summary>Runs the custom-trained disease models and keeps each signed-in user's screening history.</summary>
public class DiseasePredictionService(IAppDbContext db, DiseaseModelRegistry models, TimeProvider time) : IDiseasePredictionService
{
    public IReadOnlyList<DiseaseModelInfo> Models() => models.Describe();

    public Task<DiseasePredictionDto> PredictAnemiaAsync(string? userId, AnemiaInput input, CancellationToken ct = default)
    {
        Validate(input);
        var minHb = input.IsFemale ? 12.5 : 13.0;
        var donation = input.Hemoglobin < 12.5
            ? "Haemoglobin is below 12.5 g/dL, the minimum for donating blood. Please do not donate until it recovers."
            : "Haemoglobin is at or above the 12.5 g/dL donation minimum.";
        return RunAsync(userId, Disease.Anemia, input.ToFeatures(), input, p => p switch
        {
            >= 0.6 => $"The model suggests anaemia is likely. Please see a doctor for a full blood count and iron studies. A typical lower limit of normal haemoglobin is about {minHb} g/dL.",
            >= 0.3 => "Borderline result. Eat iron-rich food and repeat the blood count in a few weeks.",
            _ => "Anaemia is unlikely from these values."
        }, donation, ct);
    }

    public Task<DiseasePredictionDto> PredictDiabetesAsync(string? userId, DiabetesInput input, CancellationToken ct = default)
    {
        Validate(input);
        var donation = input.Glucose >= 200
            ? "Very high glucose. Please see a doctor before donating."
            : "People whose diabetes is controlled with diet or tablets can usually donate; insulin users should ask the blood bank.";
        return RunAsync(userId, Disease.Diabetes, input.ToFeatures(), input, p => p switch
        {
            >= 0.6 => "The model suggests a high risk of type-2 diabetes. Please get an HbA1c or fasting glucose test from a doctor.",
            >= 0.3 => "Moderate risk. Keep an eye on weight and diet, and get a fasting glucose test at your next check-up.",
            _ => "Low risk from these values."
        }, donation, ct);
    }

    public Task<List<HealthScreeningDto>> GetHistoryAsync(string userId, CancellationToken ct = default) =>
        db.HealthScreenings.AsNoTracking().Where(h => h.UserId == userId).OrderByDescending(h => h.CreatedAt).Take(20)
            .Select(h => new HealthScreeningDto(h.Id, h.Disease, h.Probability, h.RiskLevel, h.CreatedAt)).ToListAsync(ct);

    public static string RiskLevel(double p) => p >= 0.6 ? "High" : p >= 0.3 ? "Moderate" : "Low";

    private async Task<DiseasePredictionDto> RunAsync(string? userId, Disease disease, double[] features, object input,
        Func<double, string> advice, string donationNote, CancellationToken ct)
    {
        var (model, metrics) = models.Get(disease);
        var p = Math.Round(model.PredictProbability(features), 4);
        var factors = model.Explain(features).Select(f => new RiskFactor(f.Feature, Math.Round(f.Contribution, 3))).ToList();
        var level = RiskLevel(p);
        if (!string.IsNullOrEmpty(userId))
        {
            db.HealthScreenings.Add(new HealthScreening
            {
                UserId = userId, Disease = disease, Probability = p, RiskLevel = level,
                InputsJson = JsonSerializer.Serialize(input), CreatedAt = time.GetLocalNow().DateTime
            });
            await db.SaveChangesAsync(ct);
        }
        return new DiseasePredictionDto(disease, p, level, factors, advice(p), donationNote, metrics);
    }

    private static void Validate(object input)
    {
        var errors = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
        if (!System.ComponentModel.DataAnnotations.Validator.TryValidateObject(input, new(input), errors, true))
            throw new BusinessRuleException(string.Join(" ", errors.Select(e => e.ErrorMessage)));
    }
}
