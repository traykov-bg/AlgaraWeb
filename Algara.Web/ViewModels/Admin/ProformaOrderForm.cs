using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace Algara.Web.ViewModels.Admin;

// Only the contact, channel and account are editable. All commercial data comes
// from the signed preview and the issued proforma read again inside the transaction.
public sealed class ProformaOrderForm
{
    [Required, StringLength(121), Display(Name = "Лице за контакт")]
    public string ContactName { get; set; } = "";

    [Required, Phone, StringLength(20), Display(Name = "Телефон")]
    public string Phone { get; set; } = "";

    [Required, StringLength(20)]
    public string Channel { get; set; } = "InStore";

    [Range(1, int.MaxValue)]
    public int? CustomerUserN { get; set; }

    public bool CustomerAgreed { get; set; }

    [Required, StringLength(10000)]
    public string SubmissionToken { get; set; } = "";

    [Required, StringLength(10000)]
    public string PreviewToken { get; set; } = "";

    [BindNever, ValidateNever] public Proforma Source { get; set; } = null!;
    [BindNever, ValidateNever] public StaffOrderForm Staff { get; set; } = new();
    [BindNever, ValidateNever] public string? Error { get; set; }
}
