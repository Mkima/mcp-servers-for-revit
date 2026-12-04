namespace RevitMCPCommandSet.Models.Common
{
    public class ViewSwitchResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string PreviousViewName { get; set; }
        public string TargetViewName { get; set; }
        public string TargetViewId { get; set; }
    }
}