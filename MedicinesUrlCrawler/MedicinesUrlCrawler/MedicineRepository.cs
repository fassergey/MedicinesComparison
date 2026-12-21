using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MedicinesUrlCrawler
{
    public class MedicineRepository
    {
        private readonly IMongoCollection<Medicine> collection;

        public MedicineRepository(string connectionString = null, string databaseName = "Medicines")
        {
            connectionString ??= Environment.GetEnvironmentVariable("MOZDOCS_MONGO_CONNECTION")
                ?? "mongodb://localhost:27017";

            var client = new MongoClient(connectionString);
            var database = client.GetDatabase(databaseName);
            collection = database.GetCollection<Medicine>("Medicines");
        }

        public Task<bool> ExistsAsync(string url) =>
            collection.Find(m => m.Url == url).AnyAsync();

        // A field-level update (never touching _id) so re-crawling an existing medicine can't collide
        // with MongoDB's immutable-_id rule; on first insert, MongoDB assigns _id itself.
        public Task UpsertAsync(Medicine medicine)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Url, medicine.Url);
            var update = Builders<Medicine>.Update
                .Set(m => m.Name, medicine.Name)
                .Set(m => m.InternationalName, medicine.InternationalName)
                .Set(m => m.Manufacturer, medicine.Manufacturer)
                .Set(m => m.DosageForm, medicine.DosageForm)
                .Set(m => m.PackagingForm, medicine.PackagingForm)
                .Set(m => m.ActiveSubstance, medicine.ActiveSubstance)
                .Set(m => m.PharmGroup, medicine.PharmGroup)
                .Set(m => m.Indications, medicine.Indications)
                .Set(m => m.ShelfLife, medicine.ShelfLife)
                .Set(m => m.RegistrationNumber, medicine.RegistrationNumber)
                .Set(m => m.RegistrationValidity, medicine.RegistrationValidity)
                .Set(m => m.AtcCode, medicine.AtcCode)
                .Set(m => m.MozOrder, medicine.MozOrder)
                .Set(m => m.Cooperation, medicine.Cooperation);

            return collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true });
        }

        public Task<long> CountAsync() =>
            collection.CountDocumentsAsync(FilterDefinition<Medicine>.Empty);

        public Task<Medicine> GetByIdAsync(string id)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Id, ObjectId.Parse(id));
            return collection.Find(filter).FirstOrDefaultAsync();
        }

        public Task<List<Medicine>> GetByIdsAsync(IEnumerable<string> ids)
        {
            var objectIds = ids.Select(ObjectId.Parse);
            var filter = Builders<Medicine>.Filter.In(m => m.Id, objectIds);
            return collection.Find(filter).ToListAsync();
        }

        // Minimal projection for one-off bulk data-fixups (e.g. re-cleaning stored text) without
        // pulling every field across the wire for the whole collection.
        public Task<List<Medicine>> GetAllCooperationAsync()
        {
            var projection = Builders<Medicine>.Projection.Include(m => m.Id).Include(m => m.Cooperation);
            return collection.Find(FilterDefinition<Medicine>.Empty).Project<Medicine>(projection).ToListAsync();
        }

        public Task UpdateCooperationAsync(ObjectId id, string cooperation)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Id, id);
            var update = Builders<Medicine>.Update.Set(m => m.Cooperation, cooperation);
            return collection.UpdateOneAsync(filter, update);
        }

        // Case-insensitive substring match across the fields a doctor is likely to search by.
        // Fine for local/dev-scale data; add a text index before relying on this at full-catalog scale.
        public async Task<List<Medicine>> SearchAsync(string query, int limit = 20)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return new List<Medicine>();
            }

            var pattern = new BsonRegularExpression(Regex.Escape(query), "i");
            var nameFilter = Builders<Medicine>.Filter.Regex(m => m.Name, pattern);
            var internationalNameFilter = Builders<Medicine>.Filter.Regex(m => m.InternationalName, pattern);
            var activeSubstanceFilter = Builders<Medicine>.Filter.Regex(m => m.ActiveSubstance, pattern);

            // Ranked tiers so a Name match always outranks an InternationalName match, which always
            // outranks an ActiveSubstance match — otherwise a medicine only turns up because the query
            // happens to appear inside its (often long, prose-y) active-substance text, with no visible
            // reason why it matched at all.
            var tiers = new[]
            {
                nameFilter,
                Builders<Medicine>.Filter.And(internationalNameFilter, Builders<Medicine>.Filter.Not(nameFilter)),
                Builders<Medicine>.Filter.And(
                    activeSubstanceFilter,
                    Builders<Medicine>.Filter.Not(nameFilter),
                    Builders<Medicine>.Filter.Not(internationalNameFilter)),
            };

            var results = new List<Medicine>();
            foreach (var tierFilter in tiers)
            {
                if (results.Count >= limit)
                {
                    break;
                }

                var matches = await collection.Find(tierFilter).Limit(limit - results.Count).ToListAsync();
                results.AddRange(matches);
            }

            return results;
        }
    }
}
