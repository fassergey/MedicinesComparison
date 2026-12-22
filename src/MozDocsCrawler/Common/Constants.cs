using System;

namespace Common
{
    public static class Constants
    {
        public const string SiteUrl = "https://mozdocs.kiev.ua";
        public const string SiteEncoding = "windows-1251";
        // "//" (descendant-or-self) picks up pharm groups at every nesting level (ul-menu0/1/2/3), not just the top level.
        public const string PharmGroupXPathSelector = "//ul[@class='ul-menu0']//a[contains(@href,'phgroup=')]";
        public const string HrefAttribute = "href";
        public const string MedicineLinkXPathSelector = "//a[contains(@href,'likiview.php?id=')]";
        public const string LabelSpanXPathSelector = "//td/span[contains(@style,'color:green')]";
        public const string CooperationXPathSelector = "//p[starts-with(normalize-space(.),'Взаємодія')]";
        public const string ResultsCountXPathSelector = "//td[contains(.,'Знайдено:')]/span";
        public const int MedicineListPageSize = 30;
    }
}
