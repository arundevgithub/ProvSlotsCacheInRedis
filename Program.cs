using Microsoft.Extensions.Configuration;
using ProvSlotsCacheInRedis.Services;

// Load configuration from appsettings.json
var configuration = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
    .Build();

var redisConnectionString = configuration["Redis:ConnectionString"] 
    ?? throw new InvalidOperationException("Redis connection string not found in appsettings.json");

Console.WriteLine("Generating ProviderSlots data...");

var generator = new ProviderSlotsGenerator();
var providerSlots = generator.GenerateProviderSlots();

Console.WriteLine($"Generated {providerSlots.Count:N0} ProviderSlots records");
Console.WriteLine($"Total Providers (NPIs): {providerSlots.Select(p => p.NPI).Distinct().Count()}");
Console.WriteLine($"Total Clinic IDs: {providerSlots.Select(p => p.ClinicID).Distinct().Count()}");
Console.WriteLine($"Date Range: {providerSlots.Min(p => p.ScheduleDate):yyyy-MM-dd} to {providerSlots.Max(p => p.ScheduleDate):yyyy-MM-dd}");
Console.WriteLine($"Total Slots: {providerSlots.Sum(p => p.Slots.Count):N0}");

// Display providers assigned to each clinic
var providersByClinic = providerSlots
    .GroupBy(p => p.ClinicID)
    .Select(g => new
    {
        ClinicID = g.Key,
        Providers = g.Select(p => p.NPI).Distinct().OrderBy(npi => npi).ToList()
    })
    .OrderBy(x => x.ClinicID)
    .ToList();

Console.WriteLine($"\n{new string('=', 80)}");
Console.WriteLine("Providers Assigned to Each Clinic");
Console.WriteLine($"{new string('=', 80)}");

foreach (var clinic in providersByClinic)
{
    Console.WriteLine($"\nClinic ID: {clinic.ClinicID}");
    Console.WriteLine($"  Total Providers: {clinic.Providers.Count}");
    Console.WriteLine($"  Providers (NPIs): {string.Join(", ", clinic.Providers)}");
}

// Get all clinic IDs and select the first one
var clinicIds = providerSlots.Select(p => p.ClinicID).Distinct().OrderBy(c => c).ToList();
var selectedClinicId = clinicIds.First();

// Filter records for the selected clinic and get first 5 days
var clinicSlots = providerSlots
    .Where(p => p.ClinicID == selectedClinicId)
    .OrderBy(p => p.ScheduleDate)
    .ThenBy(p => p.NPI)
    .ToList();

var first5Days = clinicSlots
    .GroupBy(p => p.ScheduleDate)
    .OrderBy(g => g.Key)
    .Take(5)
    .ToList();

Console.WriteLine($"\n{new string('=', 80)}");
Console.WriteLine($"Schedule for Clinic ID: {selectedClinicId} (First 5 Days)");
Console.WriteLine($"{new string('=', 80)}");

foreach (var dayGroup in first5Days)
{
    var date = dayGroup.Key;
    var dayName = date.ToString("dddd");
    
    Console.WriteLine($"\n{dayName}, {date:yyyy-MM-dd}");
    Console.WriteLine($"{new string('-', 80)}");
    
    var providersForDay = dayGroup.OrderBy(p => p.NPI).ToList();
    
    foreach (var slot in providersForDay)
    {
        Console.WriteLine($"  Provider NPI: {slot.NPI}");
        Console.WriteLine($"    Time Interval: {slot.Slots.FirstOrDefault() ?? "N/A"} - {slot.Slots.LastOrDefault() ?? "N/A"}");
        Console.WriteLine($"    Total Slots: {slot.Slots.Count}");
        Console.WriteLine($"    Slots: {string.Join(", ", slot.Slots)}");
        Console.WriteLine();
    }
}

Console.WriteLine($"\n{new string('=', 80)}");

// Add all provider slots to Redis
Console.WriteLine($"\nAdding all ProviderSlots records to Redis...");
Console.WriteLine($"Redis Connection: {redisConnectionString}");

using var redisService = new RedisService(redisConnectionString);

try
{
    // Group records by clinic before adding
    var recordsByClinic = providerSlots
        .GroupBy(p => p.ClinicID)
        .OrderBy(g => g.Key)
        .ToList();

    var clinicCounts = new Dictionary<int, int>();

    // Add all records to Redis
    await redisService.AddProviderSlotsBatchAsync(providerSlots);
    Console.WriteLine($"Successfully added {providerSlots.Count:N0} total records to Redis!");

    // Count keys added for each clinic
    foreach (var clinicGroup in recordsByClinic)
    {
        clinicCounts[clinicGroup.Key] = clinicGroup.Count();
    }

    // Display count for each clinic
    Console.WriteLine($"\n{new string('=', 80)}");
    Console.WriteLine("Redis Keys Added by Clinic:");
    Console.WriteLine($"{new string('=', 80)}");
    
    foreach (var clinic in clinicCounts.OrderBy(c => c.Key))
    {
        Console.WriteLine($"Clinic ID {clinic.Key}: {clinic.Value:N0} keys");
    }

    // Display sample keys from first clinic
    var firstClinicRecords = recordsByClinic.First().Take(5).ToList();
    Console.WriteLine($"\nSample Redis Keys created (from Clinic {recordsByClinic.First().Key}):");
    foreach (var record in firstClinicRecords)
    {
        var dateString = record.ScheduleDate.ToString("yyyyMMdd");
        var key = $"ProviderSlots:{record.NPI}:{record.ClinicID}:{dateString}";
        Console.WriteLine($"  {key}");
    }
}
catch (Exception ex)
{
    Console.WriteLine($"Error adding records to Redis: {ex.Message}");
    Console.WriteLine("Make sure Redis server is running and connection string is correct.");
}

Console.WriteLine($"\n{new string('=', 80)}");

// Print all keys for 10 NPIs
var allNPIs = providerSlots.Select(p => p.NPI).Distinct().OrderBy(npi => npi).Take(20).ToList();
Console.WriteLine($"\nRetrieving all Redis keys for {allNPIs.Count} NPIs: {string.Join(", ", allNPIs)}...");

try
{
    var startTime = DateTime.Now;
    var npiKeys = await redisService.GetAllKeysForNPIsAsync(allNPIs);
    var endTime = DateTime.Now;
    var getAllKeysTime = (endTime - startTime).TotalMilliseconds;
    Console.WriteLine($"\nTime taken for GetAllKeysForNPIsAsync: {getAllKeysTime:F2} ms");
    // Call GetAllKeysForNPIsUsingSetsAsync and measure the time taken
    startTime = DateTime.Now;
    var npiKeysUsingSets = await redisService.GetAllKeysForNPIsUsingSetsAsync(allNPIs);
    endTime = DateTime.Now;
    var getAllKeysUsingSetsTime = (endTime - startTime).TotalMilliseconds;
    Console.WriteLine($"\nTime taken for GetAllKeysForNPIsUsingSetsAsync: {getAllKeysUsingSetsTime:F2} ms");

    // Compare results from both approaches
    var set1 = new HashSet<string>(npiKeys);
    var set2 = new HashSet<string>(npiKeysUsingSets);

    if (set1.SetEquals(set2))
    {
        Console.WriteLine("✅ GetAllKeysForNPIsAsync and GetAllKeysForNPIsUsingSetsAsync returned the same set of keys.");
    }
    else
    {
        Console.WriteLine("⚠️ Discrepancy detected between GetAllKeysForNPIsAsync and GetAllKeysForNPIsUsingSetsAsync results.");
        var onlyIn1 = set1.Except(set2).ToList();
        var onlyIn2 = set2.Except(set1).ToList();
        if (onlyIn1.Any())
        {
            Console.WriteLine($"  Keys only in GetAllKeysForNPIsAsync ({onlyIn1.Count}):");
            foreach (var key in onlyIn1.Take(5))
                Console.WriteLine($"    {key}");
            if (onlyIn1.Count > 5)
                Console.WriteLine("    ...");
        }
        if (onlyIn2.Any())
        {
            Console.WriteLine($"  Keys only in GetAllKeysForNPIsUsingSetsAsync ({onlyIn2.Count}):");
            foreach (var key in onlyIn2.Take(5))
                Console.WriteLine($"    {key}");
            if (onlyIn2.Count > 5)
                Console.WriteLine("    ...");
        }
    }

    
    if (npiKeys.Any())
    {
        Console.WriteLine($"\nFound {npiKeys.Count} total keys for {allNPIs.Count} NPIs:");
        Console.WriteLine($"{new string('=', 80)}");
        
        // Get all values in one batch command and measure time
        startTime = DateTime.Now;
        var keyValuePairs = await redisService.GetValuesByKeysAsync(npiKeys);
        endTime = DateTime.Now;
        var getValuesTime = (endTime - startTime).TotalMilliseconds;
        
        Console.WriteLine($"\nTime taken for GetValuesByKeysAsync: {getValuesTime:F2} ms");
        
        // Measure time for processing/retrieving the data
        startTime = DateTime.Now;
        
        // Group keys by NPI and count them
        var keysByNPI = npiKeys
            .GroupBy(key => 
            {
                var parts = key.Split(':');
                return parts.Length > 1 ? parts[1] : "Unknown";
            })
            .OrderBy(g => g.Key)
            .ToList();
        
        Console.WriteLine($"\nNumber of keys per NPI:");
        Console.WriteLine($"{new string('-', 80)}");
        foreach (var npiGroup in keysByNPI)
        {
            Console.WriteLine($"NPI {npiGroup.Key}: {npiGroup.Count()} keys");
        }
        
        endTime = DateTime.Now;
        var processingTime = (endTime - startTime).TotalMilliseconds;
        Console.WriteLine($"\n{new string('=', 80)}");

    }
    else
    {
        Console.WriteLine($"\nNo keys found for the specified NPIs.");
    }
}
catch (Exception ex)
{
    Console.WriteLine($"Error retrieving keys: {ex.Message}");
}

// Use a date range from 1/26 to 2/5
var rangeStart = new DateTime(2026, 1, 26);
var rangeEnd = new DateTime(2026, 2, 5);

Console.WriteLine($"\nComparing key lists for date range {rangeStart:yyyy-MM-dd} to {rangeEnd:yyyy-MM-dd}");

// Capture time taken for GetKeysForNPIsAndDateRangeAsync
// Dates are 1 day apart to minimize the time taken for the test
var startScan = DateTime.Now;
var keysFromScan = await redisService.GetKeysForNPIsAndDateRangeAsync(allNPIs, rangeStart, rangeStart.AddDays(1));
var endScan = DateTime.Now;
var scanTime = (endScan - startScan).TotalMilliseconds;
Console.WriteLine($"\nGetKeysForNPIsAndDateRangeAsync returned {keysFromScan.Count} keys in {scanTime:F2} ms.");

// Capture time taken for GetKeysForNPIsAndDateRangeUsingSetsAsync
var startSet = DateTime.Now;
var keysFromSets = await redisService.GetKeysForNPIsAndDateRangeUsingSetsAsync(allNPIs, rangeStart, rangeEnd);
var endSet = DateTime.Now;
var setTime = (endSet - startSet).TotalMilliseconds;
Console.WriteLine($"GetKeysForNPIsAndDateRangeUsingSetsAsync returned {keysFromSets.Count} keys in {setTime:F2} ms.");

var extraInScan = keysFromScan.Except(keysFromSets).ToList();
var extraInSets = keysFromSets.Except(keysFromScan).ToList();
var commonCount = keysFromScan.Intersect(keysFromSets).Count();

Console.WriteLine($"\nIntersection has {commonCount} keys.");
if (extraInScan.Any())
{
    Console.WriteLine($"\nKeys only in GetKeysForNPIsAndDateRangeAsync ({extraInScan.Count}):");
    foreach (var key in extraInScan.Take(5))
        Console.WriteLine(key);
    if (extraInScan.Count > 5)
        Console.WriteLine("...");
}
if (extraInSets.Any())
{
    Console.WriteLine($"\nKeys only in GetKeysForNPIsAndDateRangeUsingSetsAsync ({extraInSets.Count}):");
    foreach (var key in extraInSets.Take(5))
        Console.WriteLine(key);
    if (extraInSets.Count > 5)
        Console.WriteLine("...");
}

if (!extraInScan.Any() && !extraInSets.Any())
{
    Console.WriteLine("\nBoth methods returned the exact same set of keys.");
}

// Retrieve values for all keys in keysFromSets and print the amount of time taken to retrieve.
if (keysFromSets.Any())
{
    var startRetrieve = DateTime.Now;
    var valuesDict = await redisService.GetValuesByKeysAsync(keysFromSets);
    var endRetrieve = DateTime.Now;
    var retrieveTime = (endRetrieve - startRetrieve).TotalMilliseconds;
    Console.WriteLine($"\nRetrieved values for {keysFromSets.Count} keys from GetKeysForNPIsAndDateRangeUsingSetsAsync in {retrieveTime:F2} ms.");
}

var startSetLua = DateTime.Now;
var keysFromSetsLua = await redisService.GetKeysForNPIsAndDateRangeUsingSetsLuaAsync(allNPIs, rangeStart, rangeEnd);
var endSetLua = DateTime.Now;
var setLuaTime = (endSetLua - startSetLua).TotalMilliseconds;
Console.WriteLine($"\nGetKeysForNPIsAndDateRangeUsingSetsLuaAsync returned {keysFromSetsLua.Count} keys in {setLuaTime:F2} ms.");


var firstFiveClinics = providerSlots
    .Select(p => p.ClinicID)
    .Distinct()
    .OrderBy(id => id)
    .Take(5)
    .ToList();

Console.WriteLine($"\nRetrieving keys for the first {firstFiveClinics.Count} clinics ({string.Join(", ", firstFiveClinics)}) using sets over date range {rangeStart:yyyy-MM-dd} to {rangeEnd:yyyy-MM-dd}...");

var clinicTimerStart = DateTime.Now;
var clinicKeys = await redisService.GetKeysForClinicsAndDateRangeUsingSetsAsync(firstFiveClinics, rangeStart, rangeEnd);
var clinicTimerEnd = DateTime.Now;
var clinicTimeMs = (clinicTimerEnd - clinicTimerStart).TotalMilliseconds;

Console.WriteLine($"\nGetKeysForClinicsAndDateRangeUsingSetsAsync returned {clinicKeys.Count} keys in {clinicTimeMs:F2} ms.");

var clinicLuaTimerStart = DateTime.Now;
var clinicKeysLua = await redisService.GetKeysForClinicsAndDateRangeUsingSetsLuaAsync(firstFiveClinics, rangeStart, rangeEnd);
var clinicLuaTimerEnd = DateTime.Now;
var clinicLuaTimeMs = (clinicLuaTimerEnd - clinicLuaTimerStart).TotalMilliseconds;

Console.WriteLine($"\nGetKeysForClinicsAndDateRangeUsingSetsLuaAsync returned {clinicKeysLua.Count} keys in {clinicLuaTimeMs:F2} ms.");

var clinicValuesStart = DateTime.Now;
var clinicValuesDict = await redisService.GetValuesByKeysAsync(clinicKeys);
var clinicValuesEnd = DateTime.Now;
var clinicValuesTimeMs = (clinicValuesEnd - clinicValuesStart).TotalMilliseconds;
Console.WriteLine($"\nRetrieved values for {clinicKeys.Count} keys using GetValuesByKeysAsync in {clinicValuesTimeMs:F2} ms.");

var clinicValuesStart2 = DateTime.Now;
var clinicValuesDict2 = await redisService.GetValuesByKeysLuaAsync(clinicKeys);
var clinicValuesEnd2 = DateTime.Now;
var clinicValuesTimeMs2 = (clinicValuesEnd2 - clinicValuesStart2).TotalMilliseconds;
Console.WriteLine($"\nRetrieved values for {clinicKeys.Count} keys using GetValuesByKeysLuaAsync in {clinicValuesTimeMs2:F2} ms.");


Console.WriteLine($"\n{new string('=', 80)}");
//Console.WriteLine("\nPress Enter to exit...");
