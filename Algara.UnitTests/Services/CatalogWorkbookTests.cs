using Algara.Data.Models;
using Algara.Web.Services.CatalogTransfer;

namespace Algara.UnitTests.Services;

public sealed class CatalogWorkbookTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExcelRoundTripPreservesHiddenIdentityAndUnrelatedProductData(bool stock)
    {
        var p = Product();
        p.OrderMode = ProductOrderMode.InquiryOnly;
        p.ManufacturingDays = 17;
        var sheets = CatalogWorkbook.Export([p], stock);
        Assert.Equal(stock ? "Наличности" : "Продукти", sheets[0].Name);
        Assert.True(sheets.Single(s => s.Name == "Служебни данни").Hidden);
        using var file = new MemoryStream(CatalogXlsx.Write(sheets));
        var reopened = CatalogXlsx.Read(file);
        Assert.True(reopened.Single(s => s.Name == "Служебни данни").Hidden);
        Assert.Equal(new[] { p.N }, CatalogWorkbook.GetProductIds(reopened));
        var f = Assert.Single(Parse(reopened, p, stock)).Form;
        Assert.Equal(ProductOrderMode.InquiryOnly, f.OrderMode);
        Assert.Equal(17, f.ManufacturingDays);
        Assert.Equal(p.N, f.N); Assert.Equal(p.Sku, f.Sku); Assert.Equal("AQIDBAUGBwg=", f.RowVersion);
        Assert.Equal(3, Assert.Single(f.Variants).StockQuantity);
        Assert.Equal(7, Assert.Single(f.Images).N); Assert.Equal(12.5m, Assert.Single(f.ShippingParcels).WeightKg);
        Assert.Equal("English chair", f.EnglishName); Assert.True(f.AllowsCourier);
    }

    [Fact]
    public void VisibleWorkbookUsesReadableNamesAndBulgarianColumns()
    {
        var sheets = CatalogWorkbook.Export([Product()], false);
        Assert.All(sheets.Where(s => !s.Hidden), s => Assert.All(s.Headers, h => Assert.DoesNotContain("ID", h)));
        Assert.DoesNotContain(sheets.Where(s => !s.Hidden).SelectMany(s => s.Headers), h => h is "RowVersion" or "OptionKind");
        Assert.Equal("Мека мебел", Value(sheets,"Продукти","Категория"));
        Assert.Equal("Дивани", Value(sheets,"Продукти","Подкатегории"));
        Assert.Equal("Дамаска", Value(sheets,"Продукти","Вид варианти"));
        Assert.Equal("Да", Value(sheets,"Продукти","Активен"));
        Assert.Equal("", Value(sheets,"Продукти","Услуга"));
        Assert.Equal("Алба", Value(sheets,"Варианти","Дамаска"));
        Assert.Equal("Синьо", Value(sheets,"Варианти","Цвят"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Да", true)]
    [InlineData(" да ", true)]
    public void BooleanValuesAreYesOrBlank(string value, bool expected)
    {
        var p = Product(); var sheets = Edit(CatalogWorkbook.Export([p], false), "Продукти", "Активен", value);
        Assert.Equal(expected, Assert.Single(Parse(sheets,p)).Form.IsActive);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("TRUE")]
    [InlineData("maybe")]
    public void UnexpectedBooleanValueIsCellError(string value)
    {
        var p = Product(); var sheets = Edit(CatalogWorkbook.Export([p], false), "Продукти", "Активен", value);
        Assert.Contains("Продукти, ред 2, Активен", Assert.Throws<InvalidDataException>(() => Parse(sheets,p)).Message);
    }

    [Theory]
    [InlineData("Продукти", "Категория", "Мека мебл")]
    [InlineData("Продукти", "Подкатегории", "Несъществуваща")]
    [InlineData("Варианти", "Дамаска", "Друга")]
    [InlineData("Варианти", "Цвят", "Синь")]
    [InlineData("Доплащания", "Дамаска", "Алб")]
    public void TyposNeverSilentlySelectSimilarNames(string sheet, string column, string value)
    {
        var p = Product(); var sheets = Edit(CatalogWorkbook.Export([p], false),sheet,column,value);
        var error = Assert.Throws<InvalidDataException>(() => Parse(sheets,p));
        Assert.Contains($"{sheet}, ред 2, {column}",error.Message); Assert.Contains(value,error.Message);
    }

    [Fact]
    public void NamesIgnoreCaseAndWhitespaceButDuplicateNamesAreRejected()
    {
        var p=Product();var sheets=Edit(CatalogWorkbook.Export([p],false),"Продукти","Категория","  мека   МЕБЕЛ  ");
        Assert.Equal(2,Assert.Single(Parse(sheets,p)).Form.CategoryN);
        var lookups=Lookups(p) with { Categories=[p.Category!,new Category {N=8,Name="мека мебел"}] };
        Assert.Contains("повече от един",Assert.Throws<InvalidDataException>(()=>CatalogWorkbook.Parse(sheets,false,Current(p),lookups)).Message);
    }

    [Fact]
    public void SubcategoriesAreScopedToCategoryAndSupportMultipleLines()
    {
        var p=Product();var lookups=Lookups(p) with {Subcategories=[new(){N=3,CategoryN=2,Name="Дивани"},new(){N=4,CategoryN=2,Name="Кресла"},new(){N=5,CategoryN=8,Name="Дивани"}]};
        var sheets=Edit(CatalogWorkbook.Export([p],false),"Продукти","Подкатегории","Дивани\nКресла");
        Assert.Equal(new[]{3,4},Assert.Single(CatalogWorkbook.Parse(sheets,false,Current(p),lookups)).Form.SelectedSubCategoryNs);
        lookups=lookups with {Subcategories=[new(){N=5,CategoryN=8,Name="Дивани"}]};
        Assert.Throws<InvalidDataException>(()=>CatalogWorkbook.Parse(sheets,false,Current(p),lookups));
    }

    [Fact]
    public void ColorNamesAreScopedToFabricAndAmbiguityIsRejected()
    {
        var p=Product();var lookups=Lookups(p) with {Colors=[p.Variants.Single().Color,new(){N=8,FabricN=10,Name="Синьо"}]};
        var f=Assert.Single(CatalogWorkbook.Parse(CatalogWorkbook.Export([p],false),false,Current(p),lookups)).Form;
        Assert.Equal(4,Assert.Single(f.Variants).CatalogColorN);
        lookups=lookups with {Colors=[p.Variants.Single().Color,new(){N=8,FabricN=9,Name="Синьо"}]};
        Assert.Contains("повече от един",Assert.Throws<InvalidDataException>(()=>CatalogWorkbook.Parse(CatalogWorkbook.Export([p],false),false,Current(p),lookups)).Message);
    }

    [Fact]
    public void NewProductAndVariantNeedOnlyNewCodesAndReadableNames()
    {
        var p=Product();
        p.OrderMode=ProductOrderMode.AllowManufacture;
        p.ManufacturingDays=18;
        var sheets=CatalogWorkbook.Export([p],false);
        sheets=Edit(sheets,"Продукти","Артикулен код","NEW");sheets=Edit(sheets,"Варианти","Код на продукта","NEW");
        sheets=Edit(sheets,"Варианти","Артикулен код","NEW-V");sheets=Edit(sheets,"Доплащания","Код на продукта","NEW");
        Assert.Empty(CatalogWorkbook.GetProductIds(sheets));
        var f=Assert.Single(CatalogWorkbook.Parse(sheets,false,new Dictionary<int,Product>(),Lookups(p))).Form;
        Assert.Equal(0,f.N);Assert.Null(f.RowVersion);Assert.Null(f.StockQuantity);Assert.Empty(f.Images);Assert.Empty(f.ShippingParcels);
        Assert.Equal(ProductOrderMode.StockOnly, f.OrderMode);
        Assert.Null(f.ManufacturingDays);
        Assert.Equal(0,Assert.Single(f.Variants).N);Assert.Null(f.Variants.Single().StockQuantity);
    }

    [Fact]
    public void MissingRowsPreserveMembershipAndUnusedMetadataDoesNotRequireDatabaseLoad()
    {
        var p=Product();var sheets=CatalogWorkbook.Export([p],false).Select(s=>s.Name is "Варианти" or "Доплащания"?s with {Rows=[]}:s).ToList();
        var f=Assert.Single(Parse(sheets,p)).Form;Assert.True(Assert.Single(f.Variants).IsActive);Assert.Single(f.FabricSurcharges);
        sheets=sheets.Select(s=>s.Name=="Продукти"?s with {Rows=[]}:s).ToList();
        Assert.Empty(CatalogWorkbook.GetProductIds(sheets));Assert.Empty(CatalogWorkbook.Parse(sheets,false,new Dictionary<int,Product>()));
    }

    [Fact]
    public void OrphanChildrenAndChangingExistingVariantColorAreErrors()
    {
        var p=Product();IReadOnlyList<CatalogSheet> sheets=CatalogWorkbook.Export([p],false).Select(s=>s.Name=="Продукти"?s with {Rows=[]}:s).ToList();
        Assert.Contains("Варианти, ред 2, Код на продукта",Assert.Throws<InvalidDataException>(()=>Parse(sheets,p)).Message);
        var lookups=Lookups(p) with {Colors=[p.Variants.Single().Color,new(){N=5,FabricN=9,Name="Червено"}]};
        sheets=Edit(CatalogWorkbook.Export([p],false),"Варианти","Цвят","Червено");
        Assert.Contains("съществуващ вариант",Assert.Throws<InvalidDataException>(()=>CatalogWorkbook.Parse(sheets,false,Current(p),lookups)).Message);
    }

    [Fact]
    public void ExistingOptionKindAndServiceTypeStayImmutable()
    {
        var p=Product();var sheets=Edit(CatalogWorkbook.Export([p],false),"Продукти","Вид варианти","Без варианти");
        Assert.Contains("Вид варианти",Assert.Throws<InvalidDataException>(()=>Parse(sheets,p)).Message);
        sheets=Edit(CatalogWorkbook.Export([p],false),"Продукти","Услуга","Да");
        Assert.Contains("Услуга",Assert.Throws<InvalidDataException>(()=>Parse(sheets,p)).Message);
    }

    [Theory]
    [InlineData("",null)]
    [InlineData("0",0)]
    [InlineData("12",12)]
    public void StockOnlyChangesQuantityAndCarriesOriginalVersion(string value,int? expected)
    {
        var p=Product();var sheets=Edit(CatalogWorkbook.Export([p],true),"Наличности","Количество",value);p.RowVersion=[9,9,9,9,9,9,9,9];
        var row=Assert.Single(Parse(sheets,p,true));var f=row.Form;
        Assert.Equal(expected,Assert.Single(f.Variants).StockQuantity);Assert.Equal("AQIDBAUGBwg=",f.RowVersion);
        Assert.Equal(100m,f.Price);Assert.Equal(3,p.Variants.Single().StockQuantity);
        Assert.Equal("Наличности, ред 2, Артикулен код",row.ErrorLocation("RowVersion"));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1000001")]
    [InlineData("1.5")]
    public void InvalidStockHasReadableCellLocation(string value)
    {
        var p=Product();var sheets=Edit(CatalogWorkbook.Export([p],true),"Наличности","Количество",value);
        Assert.Contains("Наличности, ред 2, Количество",Assert.Throws<InvalidDataException>(()=>Parse(sheets,p,true)).Message);
    }

    [Fact]
    public void StockRejectsDuplicateAndForeignCodes()
    {
        var p=Product();var sheets=CatalogWorkbook.Export([p],true).Select(s=>s.Name=="Наличности"?s with {Rows=s.Rows.Concat(s.Rows).ToList()}:s).ToList();
        Assert.Contains("ред 3",Assert.Throws<InvalidDataException>(()=>Parse(sheets,p,true)).Message);
        Assert.Throws<InvalidDataException>(()=>Parse(Edit(CatalogWorkbook.Export([p],true),"Наличности","Артикулен код","FOREIGN"),p,true));
    }

    [Fact]
    public void ServiceHasNoStockAndPhysicalCatalogInputIsRejected()
    {
        var p=new Product {N=10,Sku="SERVICE",Name="Монтаж",IsService=true,Price=0,RowVersion=[1,2,3,4,5,6,7,8]};
        Assert.Empty(CatalogWorkbook.Export([p],true).Single(s=>s.Name=="Наличности").Rows);
        Assert.True(Assert.Single(Parse(CatalogWorkbook.Export([p],false),p)).Form.IsService);
        Assert.Throws<InvalidDataException>(()=>Parse(Edit(CatalogWorkbook.Export([p],false),"Продукти","Ширина (см)","5"),p));
    }

    [Theory]
    [InlineData("")]
    [InlineData("AQID")]
    [InlineData("not-base64!!")]
    public void InvalidHiddenVersionRejectsFileBeforeDatabaseLookup(string version)
    {
        var p=Product();var sheets=Edit(CatalogWorkbook.Export([p],false),"Служебни данни","Версия на продукта",version,1);
        Assert.Throws<InvalidDataException>(()=>CatalogWorkbook.GetProductIds(sheets));Assert.Throws<InvalidDataException>(()=>Parse(sheets,p));
    }

    [Fact]
    public void MissingOrMismatchedMetadataCannotSilentlyUpdateExistingProduct()
    {
        var p=Product();var sheets=CatalogWorkbook.Export([p],false);
        Assert.Throws<InvalidDataException>(()=>Parse(sheets.Where(s=>s.Name!="Служебни данни").ToList(),p));
        var missing=sheets.Select(s=>s.Name=="Служебни данни"?s with {Rows=s.Rows.Take(1).ToList()}:s).ToList();
        Assert.Throws<InvalidDataException>(()=>Parse(missing,p));
        var other=Product();other.N=999;
        Assert.Throws<InvalidDataException>(()=>CatalogWorkbook.Parse(sheets,false,new Dictionary<int,Product>{[999]=other},Lookups(p)));
    }

    [Fact]
    public void ReorderedColumnsKeepIdentityAndActualFieldLocations()
    {
        var p=Product();var sheets=CatalogWorkbook.Export([p],false).Select(s=>s with {Headers=s.Headers.Reverse().ToList(),Rows=s.Rows.Select(r=>(IReadOnlyList<string>)r.Reverse().ToList()).ToList()}).ToList();
        var row=Assert.Single(Parse(sheets,p));Assert.Equal(p.N,row.Form.N);
        Assert.Equal("Продукти, ред 2, Цена (€)",row.ErrorLocation("Price"));
        Assert.Equal("Варианти, ред 2, Цвят",row.ErrorLocation("Variants[0].CatalogColorN"));
        Assert.Equal("Доплащания, ред 2, Дамаска",row.ErrorLocation("FabricSurcharges[0].FabricN"));
        Assert.Equal("Продукти, ред 2, Артикулен код",row.ErrorLocation("RowVersion"));
    }

    [Fact]
    public void BlankPhysicalRowsKeepErrorNumbersAndModeIsStrict()
    {
        var p=Product();var sheets=CatalogWorkbook.Export([p],true).Select(s=>s.Name=="Наличности"?s with {Rows=new[]{(IReadOnlyList<string>)["","","",""]}.Concat(s.Rows).ToList()}:s).ToList();
        Assert.Equal("Наличности, ред 3",Assert.Single(Parse(sheets,p,true)).Location);
        Assert.Contains("ред 3",Assert.Throws<InvalidDataException>(()=>Parse(Edit(sheets,"Наличности","Количество","bad",1),p,true)).Message);
        Assert.Throws<InvalidDataException>(()=>Parse(sheets,p,false));
    }

    private static List<CatalogImportRow> Parse(IReadOnlyList<CatalogSheet> sheets,Product p,bool stock=false)=>CatalogWorkbook.Parse(sheets,stock,Current(p),Lookups(p));
    private static Dictionary<int,Product> Current(Product p)=>new(){[p.N]=p};
    private static CatalogLookups Lookups(Product p)=>new(p.Category==null?[]:[p.Category],p.ProductSubCategories.Select(s=>s.SubCategory).ToList(),p.Variants.Select(v=>v.Color).Where(c=>c!=null).ToList(),p.FabricSurcharges.Select(s=>s.Fabric).Where(f=>f!=null).ToList());
    private static string Value(IReadOnlyList<CatalogSheet> sheets,string sheet,string column)=>sheets.Single(s=>s.Name==sheet).Rows[0][sheets.Single(s=>s.Name==sheet).Headers.ToList().IndexOf(column)];
    private static IReadOnlyList<CatalogSheet> Edit(IReadOnlyList<CatalogSheet> sheets,string sheet,string column,string value,int row=0)=>sheets.Select(s=>s.Name!=sheet?s:s with {Rows=s.Rows.Select((r,i)=>i!=row?r:(IReadOnlyList<string>)r.Select((v,c)=>s.Headers[c]==column?value:v).ToList()).ToList()}).ToList();
    private static Product Product()
    {
        var category=new Category{N=2,Name="Мека мебел"};var sub=new SubCategory{N=3,CategoryN=2,Name="Дивани"};
        var fabric=new Fabric{N=9,Name="Алба"};var color=new CatalogColor{N=4,FabricN=9,Fabric=fabric,Name="Синьо"};
        return new(){N=12,Sku="000123",Name="Стол",Price=100m,RowVersion=[1,2,3,4,5,6,7,8],CategoryN=2,Category=category,
            ProductSubCategories=[new(){ProductN=12,SubCategoryN=3,SubCategory=sub}],OptionKind=ProductOptionKind.Fabric,IsActive=true,AllowsCourier=true,
            Translations=[new(){Language="en",Name="English chair"}],Images=[new(){N=7,ProductN=12,ImageUrl="/image.jpg",DisplayOrder=0}],ShippingParcels=[new(){Position=1,WeightKg=12.5m}],
            Variants=[new(){N=20,ProductN=12,CatalogColorN=4,Color=color,Sku="V-001",StockQuantity=3,ProductImageN=7,IsActive=true,IsDefault=true}],FabricSurcharges=[new(){FabricN=9,Fabric=fabric,Surcharge=0}]};
    }
}
