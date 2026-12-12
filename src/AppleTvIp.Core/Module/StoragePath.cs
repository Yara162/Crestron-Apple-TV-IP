namespace AppleTvIp.Core.Module
{
    /// <summary>Where the module keeps its files (credentials, app slots).</summary>
    public static class StoragePath
    {
        /// <summary>
        /// "&lt;root&gt;/user/AppleTV-IP/". The root is the processor's application root directory; it is
        /// empty on some processors (the RMC4), where the path is "/user/AppleTV-IP/".
        /// </summary>
        public static string Resolve(string root)
        {
            string r = (root ?? "").Trim().TrimEnd('/', '\\');
            return r + "/user/AppleTV-IP/";
        }
    }
}
