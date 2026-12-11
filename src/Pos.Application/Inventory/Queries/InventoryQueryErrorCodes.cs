namespace Pos.Application.Inventory.Queries;

public static class InventoryQueryErrorCodes
{
    public const string PageNumberOutOfRange = "Inventory.PageNumberOutOfRange";
    public const string PageSizeOutOfRange = "Inventory.PageSizeOutOfRange";
    public const string SearchTermTooLong = "Inventory.SearchTermTooLong";
    public const string InvalidDateRange = "Inventory.InvalidDateRange";
    public const string InvalidMovementType = "Inventory.InvalidMovementType";
    public const int MaxSearchTermLength = 100;
}
