using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace MedicinesUrlCrawler
{
    // Tolerate stored fields the current class doesn't declare (e.g. a running process with an
    // older build of this class hitting documents written by a newer one) instead of a hard crash.
    [BsonIgnoreExtraElements]
    public class Medicine
    {
        public ObjectId Id { get; set; }
        public string Url { get; set; }
        // "mozdocs" or "drlz" — which site this record was scraped from.
        public string Source { get; set; }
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
