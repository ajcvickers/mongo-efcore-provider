/* Copyright 2023-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Globalization;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// The client's time zone in a form the server accepts, for the calendar operations on <c>DateTime.Now</c> and <c>DateTime.Today</c>.
/// </summary>
internal static class ClientTimeZone
{
    /// <summary>
    /// The IANA name of <paramref name="zone"/>, or its offset if it has no such name and never changes its offset; <see langword="null"/> if the
    /// server can't be told about it. The server rejects Windows names.
    /// </summary>
    public static string? GetServerName(TimeZoneInfo zone)
    {
        if (zone.HasIanaId)
            return zone.Id;

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var name))
            return name;

        if (zone.SupportsDaylightSavingTime || zone.GetAdjustmentRules().Length > 0)
            return null;

        var offset = zone.BaseUtcOffset;
        return (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }
}
