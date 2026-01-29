namespace ProvSlotsCacheInRedis.Models;

public class ProviderSlots
{
    public string NPI { get; set; } = string.Empty;
    public DateTime ScheduleDate { get; set; }
    public int ClinicID { get; set; }
    public List<string> Slots { get; set; } = new List<string>();
}
