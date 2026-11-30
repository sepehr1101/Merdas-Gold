using MerdasGold.Features.Catalog.Entities;
using MerdasGold.Features.Catalog.Models;
using MerdasGold.Features.Catalog.Services;
using MerdasGold.Features.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MerdasGold.Tests;

public sealed class CatalogPublicationFlowTests
{
    [CommerceSqlFact]
    [Trait("Category", "Database")]
    public async Task DraftWithoutPricingCanBeSavedAndOnlyPublishesAfterReadinessIsComplete()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("MERDAS_TEST_SQL"))
        {
            InitialCatalog = "MerdasPublicationTest_" + Guid.NewGuid().ToString("N")
        };
        var options = new DbContextOptionsBuilder<MerdasGoldDbContext>().UseSqlServer(connection.ConnectionString).Options;
        var factory = new CustomerOrderIntegrationTests.Factory(options);
        await using var db = factory.CreateDbContext();
        try
        {
            await db.Database.MigrateAsync();
            const string code = "DRAFT-01";
            var actor = new CatalogActor("admin", "admin", "test");
            var category = new ProductCategory { Name = "Test category", Slug = "publication-test", ProductType = new ProductType { Name = "Test type" } };
            db.Add(category);
            await db.SaveChangesAsync();
            var service = new CatalogService(factory);
            var model = new ProductEditModel { Title = "Draft", Code = code, PrimaryCategoryId = category.Id };
            var saved = await service.SaveProductAsync(model, new Dictionary<int, string>(), [], actor, default);
            Assert.Equal(CatalogSaveResult.Saved, saved.Result);

            var editor = await service.GetEditorAsync(saved.Id);
            Assert.Equal("draft-01", editor.Product.Slug);
            Assert.Null(editor.Product.MakingFeePercent);
            Assert.NotEmpty(editor.MissingRequirements);
            Assert.Equal(CatalogSaveResult.NotReady, await service.PublishProductAsync(saved.Id, editor.Product.RowVersion, actor, default));
            Assert.Equal(CatalogSaveResult.DuplicateCode,
                (await service.SaveProductAsync(model, new Dictionary<int, string>(), [], actor, default)).Result);
            var duplicateAddress = new ProductEditModel
            {
                Title = "Another draft", Code = "DRAFT-02", Slug = "DRAFT-01", PrimaryCategoryId = category.Id
            };
            Assert.Equal(CatalogSaveResult.DuplicateSlug,
                (await service.SaveProductAsync(duplicateAddress, new Dictionary<int, string>(), [], actor, default)).Result);

            editor.Product.MakingFeePercent = 0;
            editor.Product.SellerProfitPercent = 0;
            Assert.Equal(CatalogSaveResult.Saved,
                (await service.SaveProductAsync(editor.Product, new Dictionary<int, string>(), [], actor, default)).Result);
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNocBAAAAIUANHt4MJiAAAAAElFTkSuQmCC");
            Assert.Equal(CatalogSaveResult.Saved,
                await service.AddImageAsync(saved.Id, png, "image/png", "test.png", "Test image", false, actor, default));
            Assert.Equal(CatalogSaveResult.Saved,
                await service.SaveVariantAsync(saved.Id, 0, "Main", "", 1.25m, 3, "available", 1, true,
                    "", new Dictionary<int, string>(), actor, default));

            var ready = await service.GetEditorAsync(saved.Id);
            Assert.True(Assert.Single(ready.Images).IsPrimary);
            var variant = Assert.Single(ready.Variants);
            Assert.Equal(1.25m, variant.ExactGoldWeightGrams);
            Assert.Equal(3, variant.Quantity);
            Assert.Empty(ready.MissingRequirements);
            Assert.Equal(CatalogSaveResult.Conflict, await service.PublishProductAsync(saved.Id, editor.Product.RowVersion, actor, default));
            Assert.Equal(CatalogSaveResult.Saved, await service.PublishProductAsync(saved.Id, ready.Product.RowVersion, actor, default));
            Assert.Equal("active", (await service.GetEditorAsync(saved.Id)).Product.Status);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Theory]
    [InlineData("", "AVA R_01", "", "ava-r-01")]
    [InlineData("", "آوا ۱۲", "", "آوا-۱۲")]
    [InlineData("", "NEW-CODE", "saved-address", "saved-address")]
    [InlineData(" New-Address ", "AVA-R01", "saved-address", "new-address")]
    public void DraftCanUseAnAddressFromTheCodeWithoutChangingAnExistingAddress(
        string requested, string code, string current, string expected)
    {
        Assert.Equal(expected, CatalogService.ResolveProductSlug(requested, code, current));
    }

    [Fact]
    public void IncompleteProductCannotBePublished()
    {
        var result = ProductPublicationReadiness.Evaluate(new(
            HasImage: false, HasSellableVariant: false, PricingComplete: true,
            CategoryTemplateMatches: true, RequiredProductAttributesComplete: true,
            RequiredVariantAttributesComplete: true, SizeValuesValid: true));

        Assert.False(result.IsReady);
        Assert.Contains("حداقل یک تصویر", result.MissingRequirements);
        Assert.Contains("تنوع فعال با وزن و موجودی معتبر", result.MissingRequirements);
    }

    [Fact]
    public void CompletedCatalogProductIsDiscoverableWithStorefrontFacets()
    {
        var readiness = ProductPublicationReadiness.Evaluate(new(true, true, true, true, true, true, true));
        Assert.True(readiness.IsReady);

        var products = new[]
        {
            new StorefrontProductCard("گردنبند آوا", "NEC-01", "۱۰۰ تومان", "/one.jpg", "/products/ava", "گردنبند",
                ["جدید"], ["رزگلد"], ["24"], 5.8m, 5.8m, true),
            new StorefrontProductCard("گردنبند سپید", "NEC-02", "ناموجود", "/two.jpg", "/products/sepid", "گردنبند",
                ["کلاسیک"], ["سفید"], ["28"], 7m, 7m, false)
        };

        var visible = StorefrontProductFilter.Apply(products,
            new(Search: "آوا", Tag: "جدید", Color: "رزگلد", Size: "24", MinWeight: 5m, MaxWeight: 6m, InStockOnly: true));

        var product = Assert.Single(visible);
        Assert.Equal("NEC-01", product.Code);
        Assert.True(product.Available);
    }
}
