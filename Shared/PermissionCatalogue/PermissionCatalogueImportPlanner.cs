namespace Assets.PermissionCatalogue;

public sealed record PermissionCatalogueImportPlan(
    IReadOnlyList<PermissionCatalogueItem> Inserts,
    int Skipped,
    IReadOnlyList<PermissionImportDuplicate> Duplicates,
    IReadOnlyList<string> Errors);

/// <summary>Provider-independent add-only validation used inside the locked import transaction.</summary>
public static class PermissionCatalogueImportPlanner
{
    public static PermissionCatalogueImportPlan Plan(
        IReadOnlyList<PermissionImportRow> incoming,
        IReadOnlyList<PermissionCatalogueChoice> modules,
        IReadOnlyList<PermissionCatalogueItem> existing,
        IReadOnlySet<int> unresolvedRolePermissionIds)
    {
        var errors = new List<string>();
        var mapped = new List<PermissionImportRow>();

        foreach (var row in incoming)
        {
            if (row.Definition.ModuleId < 1)
            {
                errors.Add($"Row {row.Row}: ModuleID must be a positive integer.");
                continue;
            }

            var moduleById = modules.Where(module => module.Id == row.Definition.ModuleId).ToArray();
            if (moduleById.Length != 1)
            {
                errors.Add($"Row {row.Row}: ModuleID {row.Definition.ModuleId} is not present in this system.");
                continue;
            }

            if (HasField(row, "ModuleDesc"))
            {
                var matches = modules.Where(module =>
                    string.Equals(module.Description, row.Definition.ModuleDescription, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length == 0)
                {
                    errors.Add($"Row {row.Row}: ModuleDesc '{row.Definition.ModuleDescription}' does not match local ModuleID {row.Definition.ModuleId}.");
                    continue;
                }
                if (matches.Length > 1)
                {
                    errors.Add($"Row {row.Row}: ModuleDesc '{row.Definition.ModuleDescription}' is ambiguous in this system.");
                    continue;
                }
                if (matches[0].Id != moduleById[0].Id)
                {
                    errors.Add($"Row {row.Row}: ModuleID {row.Definition.ModuleId} does not identify the module named '{row.Definition.ModuleDescription}'.");
                    continue;
                }
            }

            mapped.Add(row with
            {
                Definition = row.Definition with { ModuleDescription = moduleById[0].Description }
            });
        }

        var distinct = new List<PermissionImportRow>();
        var duplicateRows = new List<PermissionImportDuplicate>();
        foreach (var row in mapped.OrderBy(item => item.Row))
        {
            var sameId = distinct.FirstOrDefault(item => item.Definition.Id == row.Definition.Id);
            if (sameId is null)
            {
                distinct.Add(row);
                continue;
            }

            if (SameRequiredDefinition(sameId.Definition, row.Definition, compareId: false) &&
                OptionalFieldsAgree(sameId, row))
            {
                var mergedFields = Fields(sameId).Concat(Fields(row)).ToHashSet(StringComparer.Ordinal);
                var mergedDefinition = MergeOptionalFields(sameId.Definition, row.Definition, Fields(row));
                var mergedRow = sameId with { Definition = mergedDefinition, ProvidedFields = mergedFields };
                distinct[distinct.IndexOf(sameId)] = mergedRow;
                duplicateRows.Add(new(row.Row, row.Definition.Id, "Identical permission definition is repeated in the workbook."));
            }
            else
            {
                errors.Add($"Row {row.Row}: Permission_ID {row.Definition.Id} has conflicting definitions in the workbook (first used on row {sameId.Row}).");
            }
        }

        var identities = new Dictionary<BusinessIdentity, PermissionImportRow>(BusinessIdentityComparer.Instance);
        foreach (var row in distinct)
        {
            var identity = BusinessIdentity.From(row.Definition);
            if (identities.TryGetValue(identity, out var first))
                errors.Add($"Row {row.Row}: the business identity is also used by Permission_ID {first.Definition.Id} on row {first.Row}.");
            else
                identities.Add(identity, row);
        }

        if (errors.Count > 0)
            return new([], 0, duplicateRows, errors);

        var existingById = existing.ToDictionary(item => item.Id);
        var inserts = new List<PermissionCatalogueItem>();
        var duplicates = new List<PermissionImportDuplicate>(duplicateRows);
        var skipped = duplicateRows.Count;

        foreach (var row in distinct)
        {
            var definition = row.Definition;
            var idExists = existingById.TryGetValue(definition.Id, out var byId);
            var identityMatches = existing.Where(item => BusinessIdentityComparer.Instance.Equals(
                BusinessIdentity.From(item), BusinessIdentity.From(definition))).ToArray();

            if (identityMatches.Length > 1)
            {
                errors.Add($"Row {row.Row}: the business identity matches multiple existing permissions and is ambiguous.");
                continue;
            }

            if (idExists)
            {
                if (SameRequiredDefinition(byId!, definition, compareId: true) &&
                    OptionalFieldsAgree(byId!, definition, Fields(row)))
                {
                    skipped++;
                    duplicates.Add(new(row.Row, definition.Id, "An identical permission definition already exists."));
                }
                else
                {
                    errors.Add($"Row {row.Row}: Permission_ID {definition.Id} is already occupied by a different definition.");
                }
                continue;
            }

            if (identityMatches.Length == 1)
            {
                if (SameRequiredDefinition(identityMatches[0], definition, compareId: false) &&
                    OptionalFieldsAgree(identityMatches[0], definition, Fields(row)))
                {
                    skipped++;
                    duplicates.Add(new(row.Row, definition.Id,
                        $"An identical business definition already exists as Permission_ID {identityMatches[0].Id}."));
                }
                else
                {
                    errors.Add($"Row {row.Row}: the business identity already exists with different definition values.");
                }
                continue;
            }

            if (unresolvedRolePermissionIds.Contains(definition.Id))
            {
                errors.Add($"Row {row.Row}: Permission_ID {definition.Id} is referenced by an unresolved Sys_RolePermission link.");
                continue;
            }

            inserts.Add(definition);
        }

        return errors.Count == 0
            ? new(inserts, skipped, duplicates, [])
            : new([], 0, duplicates, errors);
    }

    private static bool SameRequiredDefinition(PermissionCatalogueItem left, PermissionCatalogueItem right, bool compareId) =>
        (!compareId || left.Id == right.Id) &&
        left.ModuleId == right.ModuleId &&
        string.Equals(left.ModuleDescription, right.ModuleDescription, StringComparison.Ordinal) &&
        left.ModuleHeader == right.ModuleHeader &&
        string.Equals(left.Level, right.Level, StringComparison.Ordinal) &&
        string.Equals(left.Page, right.Page, StringComparison.Ordinal) &&
        string.Equals(left.Name, right.Name, StringComparison.Ordinal) &&
        string.Equals(left.Description, right.Description, StringComparison.Ordinal) &&
        left.DisplayOrder == right.DisplayOrder &&
        left.Enabled == right.Enabled &&
        left.DateCaptured.Ticks == right.DateCaptured.Ticks &&
        string.Equals(left.DeveloperWhoCaptured, right.DeveloperWhoCaptured, StringComparison.Ordinal);

    private static bool OptionalFieldsAgree(PermissionImportRow left, PermissionImportRow right) =>
        OptionalFieldsAgree(left.Definition, right.Definition, Fields(left).Intersect(Fields(right), StringComparer.Ordinal));

    private static bool OptionalFieldsAgree(
        PermissionCatalogueItem existing,
        PermissionCatalogueItem incoming,
        IEnumerable<string> fields)
    {
        foreach (var field in fields)
        {
            var same = field switch
            {
                "TypeDesc" => string.Equals(existing.TypeDescription, incoming.TypeDescription, StringComparison.Ordinal),
                "DateModified" => existing.DateModified?.Ticks == incoming.DateModified?.Ticks,
                "DeveloperWhoModified" => string.Equals(existing.DeveloperWhoModified, incoming.DeveloperWhoModified, StringComparison.Ordinal),
                "ModuleDesc" => string.Equals(existing.ModuleDescription, incoming.ModuleDescription, StringComparison.Ordinal),
                _ => false
            };
            if (!same) return false;
        }
        return true;
    }

    private static PermissionCatalogueItem MergeOptionalFields(
        PermissionCatalogueItem first,
        PermissionCatalogueItem next,
        IReadOnlySet<string> nextFields) =>
        first with
        {
            TypeDescription = nextFields.Contains("TypeDesc") ? next.TypeDescription : first.TypeDescription,
            DateModified = nextFields.Contains("DateModified") ? next.DateModified : first.DateModified,
            DeveloperWhoModified = nextFields.Contains("DeveloperWhoModified")
                ? next.DeveloperWhoModified : first.DeveloperWhoModified
        };

    private static IReadOnlySet<string> Fields(PermissionImportRow row) =>
        row.ProvidedFields ?? new HashSet<string>(
            ["ModuleDesc", "TypeDesc", "DateModified", "DeveloperWhoModified"], StringComparer.Ordinal);

    private static bool HasField(PermissionImportRow row, string field) => Fields(row).Contains(field);

    private readonly record struct BusinessIdentity(string Module, string Level, string Page, string Name)
    {
        public static BusinessIdentity From(PermissionCatalogueItem item) =>
            new(item.ModuleDescription, item.Level, item.Page, item.Name);
    }

    private sealed class BusinessIdentityComparer : IEqualityComparer<BusinessIdentity>
    {
        public static readonly BusinessIdentityComparer Instance = new();

        public bool Equals(BusinessIdentity left, BusinessIdentity right) =>
            string.Equals(left.Module, right.Module, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(left.Level, right.Level, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(left.Page, right.Page, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(BusinessIdentity value)
        {
            var hash = new HashCode();
            hash.Add(value.Module, StringComparer.OrdinalIgnoreCase);
            hash.Add(value.Level, StringComparer.OrdinalIgnoreCase);
            hash.Add(value.Page, StringComparer.OrdinalIgnoreCase);
            hash.Add(value.Name, StringComparer.OrdinalIgnoreCase);
            return hash.ToHashCode();
        }
    }
}