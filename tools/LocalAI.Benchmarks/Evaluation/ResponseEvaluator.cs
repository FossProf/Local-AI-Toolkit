using System.Text.Json;
using System.Text.RegularExpressions;
using LocalAI.Benchmarks.Model;
using LocalAI.Core.Models;

namespace LocalAI.Benchmarks.Evaluation;

public sealed class ResponseEvaluator
{
    public IReadOnlyList<CaseValidationResult> Evaluate(BenchmarkCase testCase, ChatResponse? response, bool transportSuccess, Exception? error)
    {
        var results = new List<CaseValidationResult>();
        var exp = testCase.Expectations ?? new BenchmarkExpectations();

        if (testCase.Unsupported)
        {
            results.Add(new CaseValidationResult { CheckName = "unsupported", Status = ValidationStatus.NotApplicable, Details = testCase.UnsupportedReason ?? "Unsupported in S2." });
            return results;
        }

        if (!transportSuccess || response is null)
        {
            results.Add(new CaseValidationResult { CheckName = "transport", Status = ValidationStatus.Fail, Details = error?.Message ?? "No response." });
            return results;
        }

        results.Add(new CaseValidationResult { CheckName = "transport", Status = ValidationStatus.Pass, Details = "Request completed." });
        var completionPass = response.Status == ChatCompletionStatus.Completed
            || (exp.ExpectLengthLimited == true && response.Status == ChatCompletionStatus.LengthLimited);
        results.Add(new CaseValidationResult
        {
            CheckName = "generation_completed",
            Status = completionPass ? ValidationStatus.Pass : ValidationStatus.Fail,
            Details = $"status={response.Status}; finish={response.FinishReason ?? "n/a"}"
        });

        var content = response.Content ?? string.Empty;

        if (exp.ExpectCompleted.HasValue)
        {
            var ok = exp.ExpectCompleted.Value ? response.Status == ChatCompletionStatus.Completed : response.Status != ChatCompletionStatus.Completed;
            results.Add(Result("expected_completion", ok, $"expectedCompleted={exp.ExpectCompleted.Value}; actual={response.Status}"));
        }

        if (exp.ExpectLengthLimited.HasValue)
        {
            var ok = exp.ExpectLengthLimited.Value ? response.Status == ChatCompletionStatus.LengthLimited : response.Status != ChatCompletionStatus.LengthLimited;
            results.Add(Result("expected_length_limited", ok, $"expectedLengthLimited={exp.ExpectLengthLimited.Value}; actual={response.Status}"));
        }

        if (exp.ExactMatch is not null)
        {
            results.Add(Result("exact_match", string.Equals(content, exp.ExactMatch, StringComparison.Ordinal),
                $"expected={Preview(exp.ExactMatch)}; actual={Preview(content)}"));
        }

        if (exp.NormalizedExactMatch is not null)
        {
            var expected = Normalize(exp.NormalizedExactMatch);
            var actual = Normalize(content);
            results.Add(Result("normalized_exact_match", string.Equals(actual, expected, StringComparison.Ordinal),
                $"expected={Preview(expected)}; actual={Preview(actual)}"));
        }

        if (exp.RequiredContains is { Count: > 0 })
        {
            foreach (var token in exp.RequiredContains)
            {
                results.Add(Result($"contains:{token}", content.Contains(token, StringComparison.OrdinalIgnoreCase), $"required token '{token}'"));
            }
        }

        if (exp.ForbiddenContains is { Count: > 0 })
        {
            foreach (var token in exp.ForbiddenContains)
            {
                results.Add(Result($"forbidden:{token}", !content.Contains(token, StringComparison.OrdinalIgnoreCase), $"forbidden token '{token}'"));
            }
        }

        if (exp.RequiredRegex is { Count: > 0 })
        {
            foreach (var pattern in exp.RequiredRegex)
            {
                results.Add(Result($"regex:{pattern}", Regex.IsMatch(content, pattern, RegexOptions.Multiline), $"required regex '{pattern}'"));
            }
        }

        if (exp.ForbiddenRegex is { Count: > 0 })
        {
            foreach (var pattern in exp.ForbiddenRegex)
            {
                results.Add(Result($"forbidden_regex:{pattern}", !Regex.IsMatch(content, pattern, RegexOptions.Multiline), $"forbidden regex '{pattern}'"));
            }
        }

        if (!string.IsNullOrWhiteSpace(exp.ExpectedClassification))
        {
            var actual = ExtractClassification(content, exp.AllowedClassifications);
            var ok = string.Equals(actual, exp.ExpectedClassification, StringComparison.OrdinalIgnoreCase);
            results.Add(Result("classification", ok, $"expected={exp.ExpectedClassification}; actual={actual ?? "(none)"}"));
        }

        if (exp.Json is not null)
        {
            EvaluateJson(exp.Json, content, results);
        }

        if (testCase.RequiresManualReview)
        {
            results.Add(new CaseValidationResult { CheckName = "manual_review", Status = ValidationStatus.ManualReviewRequired, Details = testCase.Notes ?? "Manual review required." });
        }

        return results;
    }

    private static void EvaluateJson(JsonExpectation expectation, string content, List<CaseValidationResult> results)
    {
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(content));
            var root = doc.RootElement;
            results.Add(Result("json_valid", true, "Valid JSON parsed."));

            if (expectation.RequiredProperties is { Count: > 0 })
            {
                foreach (var prop in expectation.RequiredProperties)
                {
                    var found = root.ValueKind == JsonValueKind.Object && root.TryGetProperty(prop, out _);
                    results.Add(Result($"json_property:{prop}", found, $"required property '{prop}'"));
                }
            }

            if (expectation.ExpectedStringValues is { Count: > 0 })
            {
                foreach (var kvp in expectation.ExpectedStringValues)
                {
                    var found = root.ValueKind == JsonValueKind.Object && root.TryGetProperty(kvp.Key, out var value)
                                && value.ValueKind == JsonValueKind.String
                                && string.Equals(value.GetString(), kvp.Value, StringComparison.Ordinal);
                    results.Add(Result($"json_value:{kvp.Key}", found, $"expected {kvp.Key}='{kvp.Value}'"));
                }
            }
        }
        catch (JsonException ex)
        {
            results.Add(Result("json_valid", false, ex.Message));
        }
    }

    private static string ExtractJson(string content)
    {
        var trimmed = content.Trim();
        var startObj = trimmed.IndexOf('{');
        var startArr = trimmed.IndexOf('[');
        var start = startObj >= 0 && (startArr < 0 || startObj < startArr) ? startObj : startArr;
        if (start < 0) return trimmed;

        var endObj = trimmed.LastIndexOf('}');
        var endArr = trimmed.LastIndexOf(']');
        var end = Math.Max(endObj, endArr);
        if (end > start) return trimmed[start..(end + 1)];
        return trimmed;
    }

    private static string? ExtractClassification(string content, IReadOnlyList<string>? allowed)
    {
        var trimmed = content.Trim();
        if (allowed is { Count: > 0 })
        {
            foreach (var candidate in allowed)
            {
                if (string.Equals(trimmed, candidate, StringComparison.OrdinalIgnoreCase)) return candidate;
            }
            foreach (var candidate in allowed)
            {
                if (Regex.IsMatch(trimmed, $@"\b{Regex.Escape(candidate)}\b", RegexOptions.IgnoreCase)) return candidate;
            }
        }

        var firstLine = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return firstLine;
    }

    public static bool? IsAutomatedValidationPassed(IReadOnlyList<CaseValidationResult> results)
    {
        var evaluable = results.Where(r => r.Status is ValidationStatus.Pass or ValidationStatus.Fail).ToList();
        if (evaluable.Count == 0) return null;
        return evaluable.All(r => r.Status == ValidationStatus.Pass);
    }

    public static bool IsTaskPassed(IReadOnlyList<CaseValidationResult> results)
        => IsAutomatedValidationPassed(results) == true;

    private static CaseValidationResult Result(string name, bool pass, string details)
        => new() { CheckName = name, Status = pass ? ValidationStatus.Pass : ValidationStatus.Fail, Details = details };

    public static string Normalize(string value)
    {
        var trimmed = value.Trim().ToLowerInvariant();
        return Regex.Replace(trimmed, @"\s+", " ");
    }

    private static string Preview(string value)
    {
        var oneLine = value.Replace("\r", "\\r").Replace("\n", "\\n");
        return oneLine.Length <= 120 ? oneLine : oneLine[..120] + "...";
    }
}
