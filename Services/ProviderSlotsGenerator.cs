using ProvSlotsCacheInRedis.Models;

namespace ProvSlotsCacheInRedis.Services;

public class ProviderSlotsGenerator
{
    private readonly Random _random = new Random();
    
    // Time intervals: 8am-6pm, 1am-6am, 9pm-11:50pm
    private readonly (TimeSpan Start, TimeSpan End)[] _timeIntervals = new[]
    {
        (new TimeSpan(8, 0, 0), new TimeSpan(18, 0, 0)),   // 8am-6pm
        (new TimeSpan(1, 0, 0), new TimeSpan(6, 0, 0)),    // 1am-6am
        (new TimeSpan(21, 0, 0), new TimeSpan(23, 50, 0))  // 9pm-11:50pm
    };

    public List<ProviderSlots> GenerateProviderSlots()
    {
        var providerSlots = new List<ProviderSlots>();
        var startDate = new DateTime(2026, 1, 26);
        
        // Generate 9 fixed Clinic IDs: 1000, 2000, 3000, ..., 9000
        var clinicIds = GenerateClinicIDs(9);
        
        // Assign 200 providers to clinics and generate hardcoded NPIs
        var providerClinicMap = new Dictionary<string, int>();
        var providerWorkingDaysMap = new Dictionary<string, HashSet<DayOfWeek>>();
        var npis = new List<string>();
        
        // Track how many providers assigned to each clinic for sequential NPI generation
        var clinicProviderCounts = new Dictionary<int, int>();
        foreach (var clinicId in clinicIds)
        {
            clinicProviderCounts[clinicId] = 0;
        }
        
        for (int i = 0; i < 200; i++)
        {
            // Deterministically assign each provider to a clinic using round-robin
            // This ensures the same provider index always gets the same clinic
            var assignedClinicId = clinicIds[i % clinicIds.Count];
            
            // Generate hardcoded NPI: first 4 digits = clinic ID, last 6 digits = sequential number
            var clinicPrefix = assignedClinicId.ToString("D4");
            clinicProviderCounts[assignedClinicId]++;
            var sequentialNumber = clinicProviderCounts[assignedClinicId].ToString("D6");
            var npi = clinicPrefix + sequentialNumber;
            
            npis.Add(npi);
            providerClinicMap[npi] = assignedClinicId;
            
            // Deterministically assign 5 working days based on NPI
            var workingDays = GetStaticWorkingDays(npi);
            providerWorkingDaysMap[npi] = workingDays;
        }
        
        // Generate slots for each provider with their assigned clinic for all 30 days
        // Only generate slots for their working days
        foreach (var npi in npis)
        {
            var assignedClinicId = providerClinicMap[npi];
            var workingDays = providerWorkingDaysMap[npi];
            
            for (int day = 0; day < 30; day++)
            {
                var scheduleDate = startDate.AddDays(day);
                
                // Only generate slots if this is a working day for the provider
                if (workingDays.Contains(scheduleDate.DayOfWeek))
                {
                    // Deterministically select time interval based on NPI and date
                    var timeInterval = GetStaticTimeInterval(npi, scheduleDate);
                    
                    // Generate slots in 10-minute intervals
                    var slots = GenerateSlotsForInterval(timeInterval.Start, timeInterval.End);
                    
                    providerSlots.Add(new ProviderSlots
                    {
                        NPI = npi,
                        ClinicID = assignedClinicId,
                        ScheduleDate = scheduleDate,
                        Slots = slots
                    });
                }
            }
        }
        
        return providerSlots;
    }

    private List<int> GenerateClinicIDs(int count)
    {
        // Generate fixed clinic IDs: 1000, 2000, 3000, ..., 9000
        var clinicIds = new List<int>();
        for (int i = 1; i <= count; i++)
        {
            clinicIds.Add(i * 1000);
        }
        return clinicIds;
    }

    private (TimeSpan Start, TimeSpan End) GetStaticTimeInterval(string npi, DateTime scheduleDate)
    {
        // Deterministically select time interval based on NPI and date
        // Use the last 2 digits of NPI and day of year to ensure consistency
        if (long.TryParse(npi.Substring(Math.Max(0, npi.Length - 2)), out var npiSuffix))
        {
            var dayOfYear = scheduleDate.DayOfYear;
            var combinedValue = (int)((npiSuffix + dayOfYear) % _timeIntervals.Length);
            return _timeIntervals[combinedValue];
        }
        
        // Fallback to first interval if parsing fails
        return _timeIntervals[0];
    }

    private HashSet<DayOfWeek> GetStaticWorkingDays(string npi)
    {
        // Deterministically assign 5 working days based on NPI
        // Use the numeric value of NPI to determine the working days pattern
        var allDays = Enum.GetValues<DayOfWeek>().OrderBy(d => d).ToList();
        var workingDays = new HashSet<DayOfWeek>();
        
        // Convert NPI to a numeric value for deterministic selection
        // Use the last 3 digits of NPI to determine the pattern
        if (long.TryParse(npi.Substring(Math.Max(0, npi.Length - 3)), out var npiSuffix))
        {
            var startIndex = (int)(npiSuffix % allDays.Count);
            
            // Select 5 days starting from the calculated index
            for (int i = 0; i < 5; i++)
            {
                var dayIndex = (startIndex + i) % allDays.Count;
                workingDays.Add(allDays[dayIndex]);
            }
        }
        else
        {
            // Fallback: use first 5 days if parsing fails
            for (int i = 0; i < 5; i++)
            {
                workingDays.Add(allDays[i]);
            }
        }
        
        return workingDays;
    }

    private List<string> GenerateSlotsForInterval(TimeSpan startTime, TimeSpan endTime)
    {
        var slots = new List<string>();
        var currentTime = startTime;
        
        while (currentTime <= endTime)
        {
            // Format as 24-hour format (HH:mm)
            var hours = currentTime.Hours;
            var minutes = currentTime.Minutes;
            var timeString = $"{hours:D2}:{minutes:D2}";
            slots.Add(timeString);
            
            // Add 10 minutes
            currentTime = currentTime.Add(TimeSpan.FromMinutes(10));
        }
        
        return slots;
    }
}
