using System.Security.Cryptography;

namespace AppleTvIp.Core.Platform
{
    public sealed class SecureRandomSource : IRandomSource
    {
        private readonly RandomNumberGenerator _rng = RandomNumberGenerator.Create();

        public byte[] Bytes(int count)
        {
            var buffer = new byte[count];
            lock (_rng)
            {
                _rng.GetBytes(buffer);
            }
            return buffer;
        }
    }
}
