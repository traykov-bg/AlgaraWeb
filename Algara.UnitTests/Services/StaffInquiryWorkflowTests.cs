using Algara.Data.Models;
using Algara.Web.Services.Inquiries;
using Algara.Web.ViewModels;

namespace Algara.UnitTests.Services;

public class StaffInquiryWorkflowTests
{
    [Theory]
    [InlineData(InquiryStatus.New, "Assign Note Offer Complete Decline")]
    [InlineData(InquiryStatus.InProgress, "Assign Note Offer Complete Decline")]
    [InlineData(InquiryStatus.Offered, "Assign Note Offer Complete Decline")]
    [InlineData(InquiryStatus.Accepted, "Assign Note Offer")]
    [InlineData(InquiryStatus.Declined, "Note Close")]
    [InlineData(InquiryStatus.Closed, "")]
    [InlineData(InquiryStatus.Converted, "")]
    public void StaffActionsMatchWorkflow(InquiryStatus status, string allowed)
    {
        var details = new InquiryDetails { Staff = true, CanManage = true, CanConvert = true, Inquiry = new() { Status = status } };
        foreach (var command in new[] { "Assign", "Note", "Offer", "Complete", "Decline", "Close", "Accept" })
        {
            var expected = allowed.Split(' ').Contains(command);
            Assert.Equal(expected, InquiryService.Next(status, command, true).HasValue);
            Assert.Equal(expected, details.CanAct(command));
        }
        details.AssignedToMe = true;
        Assert.False(details.CanAct("Assign"));
        Assert.Null(InquiryService.Next(status, "Assign", true, assignedToMe: true));
        Assert.False(details.CanCreateOrder);
        details.Inquiry.Offers.Add(new() { LinesJson = "[{}]" });
        Assert.Equal(status == InquiryStatus.Accepted, details.CanCreateOrder);
        details.Inquiry.OrderN = 9;
        Assert.False(details.CanCreateOrder);
    }

    [Fact]
    public void StaffCanConfirmOnlyExistingOfferWithoutOrderCreationRights()
    {
        var details = new InquiryDetails { Staff = true, CanManage = true, Inquiry = new() { Status = InquiryStatus.Offered } };
        Assert.False(details.CanAct("Complete"));
        Assert.False(details.CanAct("Offer"));
        details.Inquiry.Offers.Add(new());
        Assert.True(details.CanAct("Complete"));
        details.CanManage = false;
        Assert.False(details.CanAct("Complete"));
        Assert.False(details.CanAct("Assign"));
    }
}
