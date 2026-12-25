using System.ComponentModel.DataAnnotations;

namespace CloudTicketAzure.Features.Common;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class NotEmptyGuidAttribute : ValidationAttribute
{
    private const string DefaultErrorMessage = "The {0} field must be a non-empty GUID.";

    public NotEmptyGuidAttribute() : base(DefaultErrorMessage)
    {
    }

    public override bool IsValid(object? value)
    {
        if (value is null)
            return true;

        return value is Guid guid && guid != Guid.Empty;
    }
}
