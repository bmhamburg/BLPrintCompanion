using System.Collections.Generic;

namespace BLPrintCompanion.Core
{
    /// <summary>
    /// Zusaetzliche Schutzschicht fuer die gestartete Druckanwendung, unabhaengig vom Hersteller.
    /// <para>
    /// Hintergrund (Analyse des eDoc-Clients): Die Anwendung laeuft mit vollen Rechten und liest
    /// Druckdaten vom Server als serialisierte Java-Objekte ohne eigenen Filter. Auf dem Klassenpfad
    /// liegt commons-collections 3.2.1, dessen "Functor"-Klassen als Gadget-Kette fuer Codeausfuehrung
    /// bekannt sind. Ein manipulierter Server oder ein Angreifer in der Verbindung koennte so Code auf
    /// dem Arbeitsplatz ausfuehren.
    /// </para>
    /// <para>
    /// Gegenmassnahme: ein prozessweiter Deserialisierungsfilter (<c>jdk.serialFilter</c>, Java 8u121+).
    /// Er ist eine reine Sperrliste bekannter Gadget-Klassen: Alles andere (z. B. JasperPrint,
    /// Collections, byte[]) bleibt erlaubt, damit der Druck unveraendert funktioniert. Der Filter wird
    /// beim Start der JVM gesetzt und kann von der Anwendung nicht mehr ersetzt werden.
    /// </para>
    /// </summary>
    public static class JvmHardening
    {
        /// <summary>Klassen und Pakete, die nie deserialisiert werden duerfen (bekannte Gadget-Ketten).</summary>
        public static readonly IReadOnlyList<string> BlockedClasses = new[]
        {
            "org.apache.commons.collections.functors.*",       // CommonsCollections 1-7 (im eDoc-Client vorhanden)
            "org.apache.commons.collections4.functors.*",
            "org.apache.commons.beanutils.BeanComparator",       // CommonsBeanutils1
            "org.codehaus.groovy.runtime.*",                     // Groovy1
            "org.mozilla.javascript.**",                         // MozillaRhino (js.jar von IcedTea-Web)
            "com.sun.org.apache.xalan.internal.xsltc.trax.*",    // TemplatesImpl (laedt Bytecode)
            "org.apache.xalan.xsltc.trax.*",
            "com.sun.rowset.*",                                  // JdbcRowSetImpl (JNDI-Lookup)
            "javax.management.BadAttributeValueExpException",    // Ausloeser fuer CommonsCollections5
            "sun.reflect.annotation.AnnotationInvocationHandler",// Ausloeser fuer CommonsCollections1, Jdk7u21
            "java.rmi.server.RemoteObjectInvocationHandler",     // JRMP-Client
            "java.rmi.server.UnicastRemoteObject",
            "sun.rmi.server.*",
            "sun.rmi.transport.**",
            "org.springframework.beans.factory.**",
            "org.springframework.core.SerializableTypeWrapper*",
            "com.mchange.v2.c3p0.**",
            "bsh.**",
            "clojure.**",
            "org.python.core.**",
            "org.hibernate.**",
            "net.sf.json.**",
            "com.sun.syndication.**",
            "org.apache.commons.fileupload.**",
            "org.apache.wicket.util.upload.**",
        };

        /// <summary>Wert fuer <c>-Djdk.serialFilter</c>: nur Sperren (<c>!</c>), keine Erlaubnisliste.</summary>
        public static string SerialFilter => "!" + string.Join(";!", BlockedClasses);

        /// <summary>JVM-Argumente, die vor der Hauptklasse stehen muessen.</summary>
        public static IEnumerable<string> JvmArguments()
        {
            yield return "-Djdk.serialFilter=" + SerialFilter;
            // JNDI darf keinen Code von fremden Adressen nachladen (Standard seit 8u191, hier ausdruecklich)
            yield return "-Dcom.sun.jndi.ldap.object.trustURLCodebase=false";
            yield return "-Dcom.sun.jndi.rmi.object.trustURLCodebase=false";
            yield return "-Dcom.sun.jndi.cosnaming.object.trustURLCodebase=false";
            yield return "-Djava.rmi.server.useCodebaseOnly=true";
        }

        /// <summary>Ausgabezeile von Java, die eine abgewehrte Deserialisierung meldet.</summary>
        public static bool IsRejection(string line)
            => line.Contains("ObjectInputFilter REJECTED", System.StringComparison.Ordinal);
    }
}
