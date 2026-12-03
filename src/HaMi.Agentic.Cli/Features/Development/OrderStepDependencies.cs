using System;
using System.Collections.Generic;
using System.Text.Json;

namespace HaMi.Agentic.Cli.Features.Development;

internal static class OrderStepDependencies
{
    internal static void Validate(JsonElement steps)
    {
        if (steps.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Invalid order step dependencies.");
        }

        int count = steps.GetArrayLength();
        if (count == 0)
        {
            throw new InvalidOperationException("Invalid order step dependencies.");
        }

        var stepIds = new HashSet<string>(StringComparer.Ordinal);
        var idsByStepIndex = new List<string>(count);
        var dependsByStepIndex = new List<HashSet<string>>(count);
        var outputsByStepId = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var allOutputs = new HashSet<string>(StringComparer.Ordinal);

        foreach (var step in steps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("Invalid order step dependencies.");
            }

            string stepId = GetRequiredString(step, "id");
            if (!stepIds.Add(stepId))
            {
                throw new InvalidOperationException("Invalid order step dependencies.");
            }

            var dependsOn = GetStringArray(step, "dependsOn");
            var dependsSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (string dependency in dependsOn)
            {
                if (!dependsSet.Add(dependency))
                {
                    throw new InvalidOperationException("Invalid order step dependencies.");
                }
            }

            var outputs = GetStringArray(step, "outputs");
            var outputSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (string output in outputs)
            {
                if (!outputSet.Add(output) || !allOutputs.Add(output))
                {
                    throw new InvalidOperationException("Invalid order step dependencies.");
                }
            }

            idsByStepIndex.Add(stepId);
            dependsByStepIndex.Add(dependsSet);
            outputsByStepId.Add(stepId, outputSet);
        }

        for (int index = 0; index < count; index++)
        {
            JsonElement step = steps[index];
            string stepId = idsByStepIndex[index];
            HashSet<string> dependsSet = dependsByStepIndex[index];

            foreach (string dependency in dependsSet)
            {
                if (string.Equals(dependency, stepId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Invalid order step dependencies.");
                }

                int dependencyIndex = idsByStepIndex.IndexOf(dependency);
                if (dependencyIndex < 0 || dependencyIndex >= index)
                {
                    throw new InvalidOperationException("Invalid order step dependencies.");
                }
            }

            if (step.TryGetProperty("inputs", out JsonElement inputsElement))
            {
                if (inputsElement.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidOperationException("Invalid order step dependencies.");
                }

                foreach (var input in inputsElement.EnumerateArray())
                {
                    if (input.ValueKind != JsonValueKind.Object)
                    {
                        throw new InvalidOperationException("Invalid order step dependencies.");
                    }

                    if (!input.TryGetProperty("source", out JsonElement sourceElement) || sourceElement.ValueKind != JsonValueKind.String)
                    {
                        throw new InvalidOperationException("Invalid order step dependencies.");
                    }

                    if (!input.TryGetProperty("id", out JsonElement inputIdElement) || inputIdElement.ValueKind != JsonValueKind.String)
                    {
                        throw new InvalidOperationException("Invalid order step dependencies.");
                    }

                    string source = sourceElement.GetString()!;
                    string inputId = inputIdElement.GetString()!;

                    if (string.Equals(source, "baseline", StringComparison.Ordinal))
                    {
                        if (!input.TryGetProperty("stepId", out JsonElement stepIdElement) || stepIdElement.ValueKind != JsonValueKind.Null)
                        {
                            throw new InvalidOperationException("Invalid order step dependencies.");
                        }
                    }
                    else if (string.Equals(source, "step", StringComparison.Ordinal))
                    {
                        if (!input.TryGetProperty("stepId", out JsonElement stepIdElement) || stepIdElement.ValueKind != JsonValueKind.String)
                        {
                            throw new InvalidOperationException("Invalid order step dependencies.");
                        }

                        string inputStepId = stepIdElement.GetString()!;
                        if (!dependsSet.Contains(inputStepId))
                        {
                            throw new InvalidOperationException("Invalid order step dependencies.");
                        }

                        if (!outputsByStepId.TryGetValue(inputStepId, out HashSet<string>? stepOutputs) || !stepOutputs.Contains(inputId))
                        {
                            throw new InvalidOperationException("Invalid order step dependencies.");
                        }
                    }
                    else
                    {
                        throw new InvalidOperationException("Invalid order step dependencies.");
                    }
                }
            }
        }
    }

    private static string GetRequiredString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("Invalid order step dependencies.");
        }

        return property.GetString()!;
    }

    private static List<string> GetStringArray(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Invalid order step dependencies.");
        }

        var values = new List<string>();
        foreach (var item in property.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException("Invalid order step dependencies.");
            }

            values.Add(item.GetString()!);
        }

        return values;
    }
}