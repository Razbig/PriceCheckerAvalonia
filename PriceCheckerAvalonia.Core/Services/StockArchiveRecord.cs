using System;

namespace PriceCheckerAvalonia.Core.Services;

public sealed class StockArchiveRecord
{
    public int Article { get; set; }
    public decimal Quantity { get; set; }
    public DateTime LastModified { get; set; }
}
