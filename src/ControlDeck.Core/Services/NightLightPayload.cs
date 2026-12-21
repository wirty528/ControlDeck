namespace ControlDeck.Core.Services;

/// <summary>
/// Pure helper for parsing and updating the Windows 10/11 CloudStore binary blob
/// stored under bluelightreductionstate\Data.
/// </summary>
public static class NightLightPayload
{
    private const int PayloadLengthIndex = 18;
    private const int FlagInsertIndex = 23;
    private const int TimestampStartIndex = 10;
    private const int TimestampEndExclusive = 15;

    public static bool IsEnabled(byte[]? data)
    {
        if (data is null || data.Length < 25)
            return false;

        return data[FlagInsertIndex] == 0x10 && data[FlagInsertIndex + 1] == 0x00;
    }

    public static byte[] SetEnabled(byte[] existingData, bool enable)
    {
        ArgumentNullException.ThrowIfNull(existingData);

        if (existingData.Length < 25)
            return CreateDefaultPayload(enable);

        bool currentlyEnabled = IsEnabled(existingData);
        byte[] result;

        if (enable && !currentlyEnabled)
        {
            // Insert 0x10, 0x00 at offset 23 and bump inner structure size at index 18 by +2.
            result = new byte[existingData.Length + 2];
            Buffer.BlockCopy(existingData, 0, result, 0, FlagInsertIndex);
            result[FlagInsertIndex] = 0x10;
            result[FlagInsertIndex + 1] = 0x00;
            Buffer.BlockCopy(existingData, FlagInsertIndex, result, FlagInsertIndex + 2, existingData.Length - FlagInsertIndex);
            result[PayloadLengthIndex] = unchecked((byte)(existingData[PayloadLengthIndex] + 2));
        }
        else if (!enable && currentlyEnabled)
        {
            // Remove 0x10, 0x00 at offset 23..24 and reduce inner structure size at index 18 by -2.
            result = new byte[existingData.Length - 2];
            Buffer.BlockCopy(existingData, 0, result, 0, FlagInsertIndex);
            Buffer.BlockCopy(existingData, FlagInsertIndex + 2, result, FlagInsertIndex, existingData.Length - (FlagInsertIndex + 2));
            result[PayloadLengthIndex] = unchecked((byte)(existingData[PayloadLengthIndex] - 2));
        }
        else
        {
            result = (byte[])existingData.Clone();
        }

        BumpCloudStoreTimestamp(result);
        return result;
    }

    public static byte[] CreateDefaultPayload(bool enable)
    {
        // Standard minimal Windows 11 CloudStore bluelightreductionstate OFF payload (41 bytes).
        byte[] offPayload =
        [
            0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06,
            0x80, 0x80, 0x80, 0x80, 0x06, 0x2A, 0x2B, 0x0E, 0x13, 0x43,
            0x42, 0x01, 0x00, 0xD0, 0x0A, 0x02, 0xC6, 0x14, 0xB8, 0xF7,
            0xAD, 0xA8, 0x80, 0xEB, 0xE1, 0x01, 0x00, 0x00, 0x00, 0x00,
            0x00
        ];

        return enable ? SetEnabled(offPayload, true) : offPayload;
    }

    private static void BumpCloudStoreTimestamp(byte[] buffer)
    {
        if (buffer.Length < TimestampEndExclusive)
            return;

        for (int i = TimestampStartIndex; i < TimestampEndExclusive; i++)
        {
            if (buffer[i] != 0xFF)
            {
                buffer[i]++;
                break;
            }
        }
    }
}
