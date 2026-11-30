using MerdasGold.Features.Catalog.Models;
using MerdasGold.Features.Catalog.Services;
using Microsoft.AspNetCore.Components;

namespace MerdasGold.Features.Catalog.Admin;

public partial class ProductEditorPage
{
    private static readonly (int Number, string Title, string Description)[] Steps = [(1, "هویت کالا", "نام و دسته‌بندی"), (2, "مشخصات", "ویژگی و محتوا"), (3, "تصاویر", "تصویر شاخص و گالری"), (4, "موجودی", "تنوع، وزن و وضعیت"), (5, "انتشار", "بررسی و پیش‌نمایش")];
    [Inject] private CatalogService Service { get; set; } = default!;
    [Inject] private ILogger<ProductEditorPage> Logger { get; set; } = default!;
    [Parameter] public int? Id { get; set; }
    [SupplyParameterFromQuery(Name = "category")] public int? CategoryId { get; set; }
    [SupplyParameterFromQuery(Name = "step")] public int? RequestedStep { get; set; }
    [SupplyParameterFromQuery(Name = "variant")] public int? VariantId { get; set; }
    [SupplyParameterFromQuery(Name = "status")] public string? Status { get; set; }
    [SupplyParameterFromQuery(Name = "error")] public string? Error { get; set; }
    private ProductEditorData? _categoryTemplate;
    private bool _changingCategory;
    private string? _categoryError;
    private IReadOnlyList<ProductTypeAttributeModel> ProductAttributes => (_categoryTemplate ?? _data)?.ProductAttributes ?? [];
    private ProductEditorData? _data; private ProductVariantModel? _variantEditor; private int _step = 1; private bool _loading = true;
    private string? Message => Error switch { "variant-invalid" => "اطلاعات تنوع را کامل کنید.", "not-ready" => "این کالا هنوز آماده انتشار نیست؛ تصویر، تنوع قابل فروش، قیمت‌گذاری، اندازه و ویژگی‌های الزامی را کامل کنید.", "piece-invalid" => "وزن دقیق و تعداد قطعه را بررسی کنید.", "image-not-found" => "تصویر موردنظر پیدا نشد؛ ممکن است قبلاً حذف شده باشد.", "image-limit" => "برای هر کالا حداکثر ۶ تصویر می‌توان ثبت کرد.", "image-invalid" => "تصویر معتبر نیست؛ PNG، JPG یا WebP تا ۵ مگابایت انتخاب کنید.", "conflict" => "اطلاعات هم‌زمان تغییر کرده است؛ صفحه را بازخوانی کنید.", "invalid" => "اطلاعات تکراری یا نامعتبر است.", _ => Status switch { "published" => "کالا در فروشگاه منتشر شد.", "saved" => "اطلاعات کالا ذخیره شد.", "variant-saved" => "تنوع کالا با موفقیت ذخیره شد.", "piece-saved" => "قطعه وزن‌دار با موفقیت ذخیره شد.", "image-deleted" => "تصویر حذف شد.", "image-primary" => "تصویر شاخص محصول تغییر کرد.", "image-saved" => "تصویر کالا با موفقیت اضافه شد.", _ => null } };
    private string CurrentTypeName
    {
        get
        {
            var template = _categoryTemplate ?? _data;
            return template?.ProductTypes.FirstOrDefault(x => x.Id == template.Product.ProductTypeId)?.Name ?? "—";
        }
    }
    private int AvailableQuantity => _data?.Variants.Where(x => x.IsActive && x.Status == "available").Sum(x => x.Quantity) ?? 0;
    protected override async Task OnParametersSetAsync()
    {
        _loading = true;
        try
        {
            _categoryTemplate = null;
            _categoryError = null;
            _data = await Service.GetEditorAsync(Id, CategoryId);
            _step = Math.Clamp(RequestedStep ?? (VariantId.HasValue ? 4 : 1), 1, Id.HasValue ? 5 : 2);
            _variantEditor = VariantId is int variantId && variantId != 0
                ? _data.Variants.FirstOrDefault(x => x.Id == variantId)
                : VariantId == 0 ? NewVariant() : null;
            OpenFirstModel();
        }
        finally { _loading = false; }
    }

    private ProductVariantModel NewVariant() => new() { DisplayOrder = _data!.Variants.Count + 1 };

    private void OpenFirstModel()
    {
        if (_step == 4 && _data?.Variants.Count == 0)
            _variantEditor ??= NewVariant();
    }

    private void GoToStep(int step)
    {
        if (_changingCategory || (!Id.HasValue && step > 2)) return;
        _step = Math.Clamp(step, 1, Id.HasValue ? 5 : 2);
        OpenFirstModel();
    }

    private async Task ChangeCategory(ChangeEventArgs args)
    {
        if (_data is null || _changingCategory) return;
        if (!int.TryParse(args.Value?.ToString(), out int categoryId))
        {
            _data.Product.PrimaryCategoryId = null;
            _categoryTemplate = null;
            return;
        }

        _changingCategory = true;
        _categoryError = null;
        try
        {
            ProductEditorData template = await Service.GetEditorAsync(null, categoryId);
            if (template.Product.PrimaryCategoryId != categoryId)
            {
                _categoryError = "این دسته‌بندی دیگر در دسترس نیست.";
                _data.Product.PrimaryCategoryId = null;
                _categoryTemplate = null;
                return;
            }

            _categoryTemplate = template;
            _data.Product.PrimaryCategoryId = categoryId;
        }
        catch (Exception error)
        {
            Logger.LogError(error, "Unable to load catalog product category {CategoryId}", categoryId);
            _categoryError = "دریافت الگوی دسته‌بندی ممکن نشد. دسته را دوباره انتخاب کنید.";
            _data.Product.PrimaryCategoryId = null;
            _categoryTemplate = null;
        }
        finally { _changingCategory = false; }
    }

    private bool IsStepComplete(int step) => step switch { 1 or 2 => Id.HasValue, 3 => _data?.Images.Count > 0, 4 => _data?.Variants.Count > 0, 5 => false, _ => false };
    private static string StatusLabel(string? status) => status switch { "active" => "فعال", "archived" => "بایگانی", _ => "پیش‌نویس" };
    private string VariantSummary(ProductVariantModel variant) { var size = string.IsNullOrWhiteSpace(variant.SizeValue) ? "" : $" · {_data!.SizeLabel} {variant.SizeValue}{(string.IsNullOrWhiteSpace(_data.SizeUnit) ? "" : $" {_data.SizeUnit}")}"; return $"{variant.ExactGoldWeightGrams:0.###} گرم{size} · {variant.Quantity} عدد · {(variant.IsActive && variant.Status == "available" ? "آماده فروش" : "غیرقابل فروش")}"; }
}

