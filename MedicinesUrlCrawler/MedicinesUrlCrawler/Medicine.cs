using MongoDB.Bson;

namespace MedicinesUrlCrawler
{
    public class Medicine
    {
        public ObjectId Id { get; set; }
        public string Url { get; set; }
        public string Name { get; set; }
        public string InternationalName { get; set; }
        public string Manufacturer { get; set; }
        public string DosageForm { get; set; }
        public string PackagingForm { get; set; }
        public string ActiveSubstance { get; set; }
        public string PharmGroup { get; set; }
        public string Indications { get; set; }
        public string ShelfLife { get; set; }
        public string RegistrationNumber { get; set; }
        public string RegistrationValidity { get; set; }
        public string AtcCode { get; set; }
        public string MozOrder { get; set; }
        public string Cooperation { get; set; }
    }
}
