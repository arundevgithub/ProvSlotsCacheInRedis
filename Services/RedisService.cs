using System.Text.Json;
using ProvSlotsCacheInRedis.Models;
using StackExchange.Redis;

namespace ProvSlotsCacheInRedis.Services;

public class RedisService : IDisposable
{
    private readonly IConnectionMultiplexer _redis;
    private readonly IDatabase _database;

    public RedisService(string connectionString)
    {
        _redis = ConnectionMultiplexer.Connect(connectionString);
        _database = _redis.GetDatabase();
    }

    public async Task AddProviderSlotsAsync(ProviderSlots providerSlots)
    {
        var dateString = providerSlots.ScheduleDate.ToString("yyyyMMdd");
        var key = $"ProviderSlots:{providerSlots.NPI}:{providerSlots.ClinicID}:{dateString}";
        var json = JsonSerializer.Serialize(providerSlots.Slots);

        // Add the string value and all three sets in a single Redis batch operation
        var npiSetKey = $"ProviderSlots:NPI:{providerSlots.NPI}";
        var clinicSetKey = $"ProviderSlots:ClinicId:{providerSlots.ClinicID}";
        var dateSetKey = $"ProviderSlots:Date:{dateString}";

        var batch = _database.CreateBatch();
        var tSetValue = batch.StringSetAsync(key, json);
        var tSetNpi = batch.SetAddAsync(npiSetKey, key);
        var tSetClinic = batch.SetAddAsync(clinicSetKey, key);
        var tSetDate = batch.SetAddAsync(dateSetKey, key);
        batch.Execute();
        await Task.WhenAll(tSetValue, tSetNpi, tSetClinic, tSetDate);
    }

    public async Task AddProviderSlotsBatchAsync(List<ProviderSlots> providerSlotsList)
    {
        var tasks = providerSlotsList.Select(slots => AddProviderSlotsAsync(slots));
        await Task.WhenAll(tasks);
    }

    public async Task<string?> GetProviderSlotsAsync(string npi, int clinicId, DateTime scheduleDate)
    {
        var dateString = scheduleDate.ToString("yyyyMMdd");
        var key = $"ProviderSlots:{npi}:{clinicId}:{dateString}";
        return await _database.StringGetAsync(key);
    }

    public async Task<List<string>> GetAllKeysForNPIAsync(string npi)
    {
        return await GetAllKeysForNPIsAsync(new List<string> { npi });
    }

    public async Task<List<string>> GetAllKeysForNPIsAsync(List<string> npis)
    {
        var keys = new HashSet<string>();
        var server = _redis.GetServer(_redis.GetEndPoints().First());
        
        // Search for keys matching each NPI pattern
        foreach (var npi in npis)
        {
            var pattern = $"ProviderSlots:{npi}:*";
            await foreach (var key in server.KeysAsync(pattern: pattern))
            {
                keys.Add(key.ToString());
            }
        }
        
        return keys.OrderBy(k => k).ToList();
    }

    public async Task<List<string>> GetAllKeysForNPIsUsingSetsAsync(List<string> npis)
    {
        if (!npis.Any())
        {
            return new List<string>();
        }
        
        // Create array of set keys for union operation
        var setKeys = npis.Select(npi => (RedisKey)$"ProviderSlots:NPI:{npi}").ToArray();
        
        // Use Redis set union to get all keys from all sets in one operation
        var unionResult = await _database.SetCombineAsync(SetOperation.Union, setKeys);
        
        // Convert RedisValue array to list of strings
        var keys = unionResult
            .Where(v => v.HasValue)
            .Select(v => v.ToString())
            .OrderBy(k => k)
            .ToList();
        
        return keys;
    }
    public async Task<List<string>> GetKeysForNPIsAndDateRangeAsync(List<string> npis, DateTime startDate, DateTime endDate)
    {
        if (npis == null || npis.Count == 0 || startDate > endDate)
            return new List<string>();
        
        var server = _redis.GetServer(_redis.GetEndPoints().First());
        var keys = new HashSet<string>();

        // For each NPI and each date in range, search for keys
        for (var dt = startDate.Date; dt <= endDate.Date; dt = dt.AddDays(1))
        {
            var dateString = dt.ToString("yyyyMMdd");
            foreach (var npi in npis)
            {
                var pattern = $"ProviderSlots:{npi}:*:{dateString}";
                await foreach (var key in server.KeysAsync(pattern: pattern))
                {
                    keys.Add(key.ToString());
                }
            }
        }

        return keys.OrderBy(k => k).ToList();
    }
    public async Task<List<string>> GetKeysForNPIsAndDateRangeUsingSetsAsync(List<string> npis, DateTime startDate, DateTime endDate)
    {
        if (npis == null || npis.Count == 0 || startDate > endDate)
            return new List<string>();

        // Prepare all (NPI, Date) pairs as key pairs for intersection
        var intersectionPairs = new List<(RedisKey npiKey, RedisKey dateKey)>();
        for (var dt = startDate.Date; dt <= endDate.Date; dt = dt.AddDays(1))
        {
            var dateKey = (RedisKey)$"ProviderSlots:Date:{dt:yyyyMMdd}";
            foreach (var npi in npis)
            {
                var npiKey = (RedisKey)$"ProviderSlots:NPI:{npi}";
                intersectionPairs.Add((npiKey, dateKey));
            }
        }

        // Batch the intersection commands to Redis using pipelines
        var batch = _database.CreateBatch();
        var tasks = new List<Task<RedisValue[]>>();
        foreach (var (npiKey, dateKey) in intersectionPairs)
        {
            // For each pair, schedule a set intersection of 2 sets (the NPI set and the date set)
            var task = batch.SetCombineAsync(SetOperation.Intersect, new RedisKey[] { npiKey, dateKey });
            tasks.Add(task);
        }
        batch.Execute();

        await Task.WhenAll(tasks);

        var results = new HashSet<string>();
        foreach (var res in tasks)
        {
            foreach (var val in res.Result.Where(v => v.HasValue))
            {
                results.Add(val.ToString());
            }
        }

        return results.OrderBy(k => k).ToList();
    }
    public async Task<List<string>> GetKeysForNPIsAndDateRangeUsingSetsLuaAsync(List<string> npis, DateTime startDate, DateTime endDate)
    {
        if (npis == null || npis.Count == 0 || startDate > endDate)
            return new List<string>();

        var npiSetKeys = npis.Select(npi => $"ProviderSlots:NPI:{npi}").ToList();
        var dateSetKeys = new List<string>();
        for (var dt = startDate.Date; dt <= endDate.Date; dt = dt.AddDays(1))
        {
            dateSetKeys.Add($"ProviderSlots:Date:{dt:yyyyMMdd}");
        }

        string lua = @"
            local npis = tonumber(ARGV[1])
            local dates = tonumber(ARGV[2])
            local seen = {}
            local accum = {}
            for i=1,npis do
                local npiKey = KEYS[i]
                for j=1,dates do
                    local dateKey = KEYS[npis + j]
                    local members = redis.call('SINTER', npiKey, dateKey)
                    for _, m in ipairs(members) do
                        if not seen[m] then
                            seen[m] = true
                            table.insert(accum, m)
                        end
                    end
                end
            end
            return accum
        ";

        var redisKeys = npiSetKeys.Concat(dateSetKeys).Select(k => (RedisKey)k).ToArray();
        var redisArgs = new RedisValue[] { npiSetKeys.Count, dateSetKeys.Count };

        var res = await _database.ScriptEvaluateAsync(lua, redisKeys, redisArgs);

        var results = new List<string>();

        if (res.IsNull)
            return results;

        if (res is RedisResult arrResult && arrResult.Type == ResultType.MultiBulk)
        {
            foreach (var entry in (RedisResult[])arrResult)
            {
                var value = entry.ToString();
                if (!string.IsNullOrEmpty(value))
                    results.Add(value);
            }
        }
        else if (res is RedisResult singleResult)
        {
            var value = singleResult.ToString();
            if (!string.IsNullOrEmpty(value))
                results.Add(value);
        }
        else
        {
            var value = res.ToString();
            if (!string.IsNullOrEmpty(value))
                results.Add(value);
        }

        return results.OrderBy(k => k).ToList();
    }
    public async Task<List<string>> GetKeysForClinicsAndDateRangeUsingSetsAsync(List<int> clinicIds, DateTime startDate, DateTime endDate)
    {
        if (clinicIds == null || clinicIds.Count == 0 || startDate > endDate)
            return new List<string>();

        // Prepare all (Clinic, Date) pairs as key pairs for intersection
        var intersectionPairs = new List<(RedisKey clinicKey, RedisKey dateKey)>();
        for (var dt = startDate.Date; dt <= endDate.Date; dt = dt.AddDays(1))
        {
            var dateKey = (RedisKey)$"ProviderSlots:Date:{dt:yyyyMMdd}";
            foreach (var clinicId in clinicIds)
            {
                var clinicKey = (RedisKey)$"ProviderSlots:ClinicId:{clinicId}";
                intersectionPairs.Add((clinicKey, dateKey));
            }
        }

        // Batch the intersection commands to Redis using pipelines
        var batch = _database.CreateBatch();
        var tasks = new List<Task<RedisValue[]>>();
        foreach (var (clinicKey, dateKey) in intersectionPairs)
        {
            var task = batch.SetCombineAsync(SetOperation.Intersect, new RedisKey[] { clinicKey, dateKey });
            tasks.Add(task);
        }
        batch.Execute();

        await Task.WhenAll(tasks);

        var results = new HashSet<string>();
        foreach (var res in tasks)
        {
            foreach (var val in res.Result.Where(v => v.HasValue))
            {
                results.Add(val.ToString());
            }
        }

        return results.OrderBy(k => k).ToList();
    }
    public async Task<List<string>> GetKeysForClinicsAndDateRangeUsingSetsLuaAsync(List<int> clinicIds, DateTime startDate, DateTime endDate)
    {
        if (clinicIds == null || clinicIds.Count == 0 || startDate > endDate)
            return new List<string>();

        // Construct all clinic set keys
        var clinicSetKeys = clinicIds.Select(id => $"ProviderSlots:ClinicId:{id}").ToList();
        // Construct all date set keys in the range
        var dateSetKeys = new List<string>();
        for (var dt = startDate.Date; dt <= endDate.Date; dt = dt.AddDays(1))
        {
            dateSetKeys.Add($"ProviderSlots:Date:{dt:yyyyMMdd}");
        }
   
        // ARGV is an array of arguments that will be passed to the Lua script.
        // ARGV[1] is the number of clinics.
        // ARGV[2] is the number of dates.
        // KEYS is an array of keys that will be passed to the Lua script. KEYS has the clinic set keys followed by the date set keys.   

        // Lua script: For each clinic, intersect with each date set individually, and union all those results
        string lua = @"
            local clinics = tonumber(ARGV[1])
            local dates = tonumber(ARGV[2])
            local seen = {}
            local accum = {}
            for i=1,clinics do
                local clinicKey = KEYS[i]
                for j=1,dates do
                    local dateKey = KEYS[clinics + j]
                    local members = redis.call('SINTER', clinicKey, dateKey)
                    for _, m in ipairs(members) do
                        if not seen[m] then
                            seen[m] = true
                            table.insert(accum, m)
                        end
                    end
                end
            end
            return accum
        ";

        // KEYS: clinic set keys + date set keys
        var redisKeys = clinicSetKeys.Concat(dateSetKeys).Select(k => (RedisKey)k).ToArray();
        // ARGV: [number_of_clinics, number_of_dates]
        var redisArgs = new RedisValue[] { clinicSetKeys.Count, dateSetKeys.Count };

        var res = await _database.ScriptEvaluateAsync(lua, redisKeys, redisArgs);

        var results = new List<string>();

        // Parse RedisResult - Lua script returns an array of strings
        if (res.IsNull)
        {
            return results;
        }

        // Handle RedisResult array type (most common case)
        if (res is RedisResult arrResult && arrResult.Type == ResultType.MultiBulk)
        {
            foreach (var entry in (RedisResult[])arrResult)
            {
                var value = entry.ToString();
                if (!string.IsNullOrEmpty(value))
                {
                    results.Add(value);
                }
            }
        }
        else if (res is RedisResult singleResult)
        {
            // Handle single result
            var value = singleResult.ToString();
            if (!string.IsNullOrEmpty(value))
            {
                results.Add(value);
            }
        }
        else
        {
            // Fallback: try to convert directly
            var value = res.ToString();
            if (!string.IsNullOrEmpty(value))
            {
                results.Add(value);
            }
        }

        return results.OrderBy(k => k).ToList();
    }
    public async Task<string?> GetValueByKeyAsync(string key)
    {
        return await _database.StringGetAsync(key);
    }

    public async Task<Dictionary<string, string?>> GetValuesByKeysAsync(List<string> keys)
    {
        var result = new Dictionary<string, string?>();
        
        if (!keys.Any())
        {
            return result;
        }
        
        // Convert string keys to RedisKey array
        var redisKeys = keys.Select(k => (RedisKey)k).ToArray();
        
        // Use MGET to get all values in one command
        var values = await _database.StringGetAsync(redisKeys);
        
        // Map keys to their values
        for (int i = 0; i < keys.Count; i++)
        {
            result[keys[i]] = values[i].HasValue ? values[i].ToString() : null;
        }
        
        return result;
    }

    public async Task<Dictionary<string, string?>> GetValuesByKeysLuaAsync(List<string> keys)
    {
        var result = new Dictionary<string, string?>();

        if (keys == null || !keys.Any())
        {
            return result;
        }

        // Lua script to fetch the values for all the keys
        var luaScript = @"
            local values = {}
            for i, key in ipairs(ARGV) do
                local val = redis.call('GET', key)
                values[i] = val
            end
            return values
        ";

        // Prepare the keys as arguments (ARGV in the script)
        RedisValue[] redisKeys = keys.Select(k => (RedisValue)k).ToArray();

        // Execute Lua script
        var redisResult = await _database.ScriptEvaluateAsync(luaScript, values: redisKeys).ConfigureAwait(false);

        // Map Lua result array to the original keys
        if (redisResult.IsNull)
        {
            // No results from Redis
            foreach (var key in keys)
            {
                result[key] = null;
            }
            return result;
        }

        if (redisResult.Type == StackExchange.Redis.ResultType.MultiBulk)
        {
            var values = (RedisResult[])redisResult;
            for (int i = 0; i < keys.Count; i++)
            {
                if (i < values.Length && !values[i].IsNull)
                {
                    result[keys[i]] = values[i].ToString();
                }
                else
                {
                    result[keys[i]] = null;
                }
            }
        }
        else
        {
            // Unexpected result - should be MultiBulk.
            foreach (var key in keys)
            {
                result[key] = null;
            }
        }

        return result;
    }

    public void Dispose()
    {
        _redis?.Dispose();
    }
}
