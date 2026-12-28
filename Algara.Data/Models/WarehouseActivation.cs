using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Algara.Data.Models;

// Absence of a row means the company is still using the catalogue stock ledger.
public sealed class WarehouseActivation
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int CompanyN { get; set; }
    [ForeignKey(nameof(CompanyN)), DeleteBehavior(DeleteBehavior.Restrict)]
    public Partner Company { get; set; } = null!;
    public DateTime ActivatedAtUtc { get; set; }
    [MaxLength(128)]
    public string ActorId { get; set; } = "";
    public string ReconciliationJson { get; set; } = "";
    public bool StockDocumentsEnabled { get; set; } = true;
    public bool AccountingDocumentsEnabled { get; set; } = true;
}
