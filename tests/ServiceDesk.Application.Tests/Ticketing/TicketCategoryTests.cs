using ServiceDesk.Modules.Ticketing.Application.Crud;
using ServiceDesk.Modules.Ticketing.Domain;
using Xunit;

namespace ServiceDesk.Application.Tests.Ticketing;

public sealed class TicketCategoryTests
{
    [Fact]
    public async Task FolderAccessIsDistinctFromAccountLogin()
    {
        var categories = await new GetTicketCategoriesUseCase().ExecuteAsync();
        Assert.Equal("Quyền truy cập thư mục", categories.Single(c => c.Code == TicketCategories.ACCESS).Name);
        Assert.Equal("Tài khoản & Đăng nhập", categories.Single(c => c.Code == TicketCategories.ACC).Name);
        Assert.Equal(7, (int)TicketCategory.ACCESS);
    }
}
