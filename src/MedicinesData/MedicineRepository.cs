using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MedicinesData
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
                .Set(m => m.Source, medicine.Source)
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
                .Set(m => m.Cooperation, medicine.Cooperation)
                .Set(m => m.InteractionFacts, medicine.InteractionFacts);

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

        // Minimal Id+Url projection for the interaction-facts backfill, which must re-fetch every
        // already-stored medicine's live page (the table structure was never persisted, see
        // DrlzSiteCrawler.CollectSectionText) rather than reading anything back out of this field.
        public Task<List<Medicine>> GetUrlsBySourceAsync(string source)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Source, source);
            var projection = Builders<Medicine>.Projection.Include(m => m.Id).Include(m => m.Url);
            return collection.Find(filter).Project<Medicine>(projection).ToListAsync();
        }

        public Task UpdateInteractionFactsAsync(ObjectId id, List<InteractionFact> facts)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Id, id);
            var update = Builders<Medicine>.Update.Set(m => m.InteractionFacts, facts);
            return collection.UpdateOneAsync(filter, update);
        }

        // Minimal projection for the LLM interaction-facts backfill — the prose text is already
        // stored, so unlike the table backfill this needs no live re-fetch, just this one field plus
        // enough to merge safely (existing facts) and to skip already-processed medicines.
        public Task<List<Medicine>> GetCooperationBySourceAsync(string source)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Source, source);
            var projection = Builders<Medicine>.Projection
                .Include(m => m.Id)
                .Include(m => m.Name)
                .Include(m => m.Cooperation)
                .Include(m => m.InteractionFacts)
                .Include(m => m.LlmInteractionFactsCheckedAt);
            return collection.Find(filter).Project<Medicine>(projection).ToListAsync();
        }

        // Re-read immediately before the LLM backfill writes, rather than trusting the bulk-fetch
        // snapshot from the start of the run — shrinks (doesn't eliminate) the window in which a
        // concurrent main-crawl UpsertAsync on the same medicine could be clobbered or clobber this.
        public async Task<List<InteractionFact>> GetInteractionFactsAsync(ObjectId id)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Id, id);
            var projection = Builders<Medicine>.Projection.Include(m => m.InteractionFacts);
            var medicine = await collection.Find(filter).Project<Medicine>(projection).FirstOrDefaultAsync();
            return medicine?.InteractionFacts ?? new List<InteractionFact>();
        }

        // One atomic update for the LLM backfill's merged facts + its skip/resume timestamp, so a
        // crash can't leave the two inconsistent with each other (there's only one write to land).
        public Task UpdateLlmInteractionFactsAsync(ObjectId id, List<InteractionFact> mergedFacts, DateTime checkedAt)
        {
            var filter = Builders<Medicine>.Filter.Eq(m => m.Id, id);
            var update = Builders<Medicine>.Update
                .Set(m => m.InteractionFacts, mergedFacts)
                .Set(m => m.LlmInteractionFactsCheckedAt, checkedAt);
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

            var escaped = Regex.Escape(query);
            var containsPattern = new BsonRegularExpression(escaped, "i");
            var startsWithPattern = new BsonRegularExpression("^" + escaped, "i");

            var nameContains = Builders<Medicine>.Filter.Regex(m => m.Name, containsPattern);
            var nameStartsWith = Builders<Medicine>.Filter.Regex(m => m.Name, startsWithPattern);
            var internationalNameContains = Builders<Medicine>.Filter.Regex(m => m.InternationalName, containsPattern);
            var internationalNameStartsWith = Builders<Medicine>.Filter.Regex(m => m.InternationalName, startsWithPattern);
            var activeSubstanceContains = Builders<Medicine>.Filter.Regex(m => m.ActiveSubstance, containsPattern);
            var activeSubstanceStartsWith = Builders<Medicine>.Filter.Regex(m => m.ActiveSubstance, startsWithPattern);

            var notName = Builders<Medicine>.Filter.Not(nameContains);
            var notInternationalName = Builders<Medicine>.Filter.Not(internationalNameContains);

            // Ranked tiers: a Name match always outranks InternationalName, which always outranks
            // ActiveSubstance (otherwise a medicine can turn up with no visible reason why it matched).
            // Within each field, a match at the very start of the text outranks one buried in the
            // middle — typing the first few letters of a drug name should surface that drug, not one
            // where those letters happen to appear mid-word.
            var tiers = new[]
            {
                nameStartsWith,
                Builders<Medicine>.Filter.And(nameContains, Builders<Medicine>.Filter.Not(nameStartsWith)),
                Builders<Medicine>.Filter.And(internationalNameStartsWith, notName),
                Builders<Medicine>.Filter.And(
                    internationalNameContains, Builders<Medicine>.Filter.Not(internationalNameStartsWith), notName),
                Builders<Medicine>.Filter.And(activeSubstanceStartsWith, notName, notInternationalName),
                Builders<Medicine>.Filter.And(
                    activeSubstanceContains, Builders<Medicine>.Filter.Not(activeSubstanceStartsWith),
                    notName, notInternationalName),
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
