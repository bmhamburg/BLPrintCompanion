using System;
using System.Linq;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Erkennt Firmen-Sicherheitsproxys (Web-Filter mit TLS-Pruefung) am Namen, z.B. im Server-Header einer
    /// Sperrseite ("Zscaler/6.2") oder im Stammzertifikat der Verbindung ("Zscaler Root CA").
    /// Dient nur fuer verstaendlichere Meldungen; an der Sicherheitspruefung aendert es nichts.
    /// </summary>
    public static class SecurityProxies
    {
        private static readonly (string Marker, string Name)[] Known =
        {
            ("Zscaler", "Zscaler"),
            ("Netskope", "Netskope"),
            ("Palo Alto", "Palo Alto Networks"),
            ("PAN-OS", "Palo Alto Networks"),
            ("Fortinet", "Fortinet"),
            ("FortiGate", "Fortinet"),
            ("Forcepoint", "Forcepoint"),
            ("Websense", "Forcepoint"),
            ("Blue Coat", "Blue Coat"),
            ("BlueCoat", "Blue Coat"),
            ("Cisco Umbrella", "Cisco Umbrella"),
            ("Sophos", "Sophos"),
            ("McAfee Web Gateway", "McAfee Web Gateway"),
            ("Skyhigh", "Skyhigh Security"),
            ("Check Point", "Check Point"),
            ("iboss", "iboss"),
        };

        /// <summary>Name des Sicherheitsproxys, wenn der Text einen bekannten Hersteller nennt, sonst null.</summary>
        public static string? Identify(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            return Known.FirstOrDefault(k => text.IndexOf(k.Marker, StringComparison.OrdinalIgnoreCase) >= 0).Name;
        }
    }
}
