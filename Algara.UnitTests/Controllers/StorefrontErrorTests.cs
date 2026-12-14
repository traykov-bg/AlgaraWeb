using Algara.Web.Controllers;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Algara.UnitTests.Controllers;

public sealed class StorefrontErrorTests
{
    // Null dependencies ensure that an error action cannot issue a catalogue or identity query.
    private static HomeController Home() => new(NullLogger<HomeController>.Instance, null!, null!, null!)
    {
        ControllerContext = new() { HttpContext = new DefaultHttpContext() }
    };

    [Theory]
    [InlineData(403, 403)]
    [InlineData(404, 404)]
    [InlineData(405, 405)]
    [InlineData(429, 429)]
    [InlineData(500, 500)]
    [InlineData(503, 503)]
    [InlineData(200, 404)]
    [InlineData(302, 404)]
    [InlineData(600, 404)]
    public void HttpError_PreservesRealErrorStatusesOnly(int code, int expected)
    {
        var controller = Home();

        var view = Assert.IsType<ViewResult>(controller.HttpError(code));

        Assert.Equal(expected, controller.Response.StatusCode);
        Assert.Equal("Error", view.ViewName);
        Assert.Equal(new ErrorViewModel(expected), view.Model);
    }

    [Fact]
    public void ExceptionPage_HasARequestIdAndDoesNotReflectTheFailedRequest()
    {
        var controller = Home();
        controller.Request.Method = HttpMethods.Post;
        controller.Request.QueryString = new("?returnUrl=private-example");

        var result = Assert.IsType<ViewResult>(controller.Error());
        var model = Assert.IsType<ErrorViewModel>(result.Model);

        Assert.Equal(500, controller.Response.StatusCode);
        Assert.Equal(500, model.StatusCode);
        Assert.False(string.IsNullOrEmpty(model.RequestId));
        Assert.DoesNotContain("private-example", model.RequestId);
    }

    [Fact]
    public void DeniedAccount_UsesTheSharedForbiddenPage()
    {
        var controller = new AccountController(null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };

        var view = Assert.IsType<ViewResult>(controller.AccessDenied());

        Assert.Equal(403, controller.Response.StatusCode);
        Assert.Equal("Error", view.ViewName);
        Assert.Equal(new ErrorViewModel(403), view.Model);
    }
}
