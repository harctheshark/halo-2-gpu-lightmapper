// 1.8.0: fallbacks that let the bake finish but can change how it looks. Before, some of them were one line in a long log and some never reached the app
// (the tags-only chain's step output and the light-probe tool's compose.log stay in files the user does not see). Each one now gets a yellow warning
// line; the known ones are also named in the run summary.
//
// The exact texts:
//   lmw_vertex.py            "*** shared-edge direction pooling unavailable (<why>) -- vertdir.bin lookup used"
//   tagchain bitmaps2d.py    "[bitmaps2d] *** re-processed bitmap group NOT modelled (<why>): <path> -- its tag pixels are decoded instead, ..."
//   lp_nearpoint.py          "WARNING: lightenv_shadow.exe not found: the point / spot light near-point terms are LEFT OUT of the probes"
//   cullmark.py              "CULLMARK: could not read the root constants of <path> (<why>) -- defaults 1.0 / 0.0 / 4.5"
//   lm_tagwriter.py          "no scenario found: the "lightmaps smooth palettes with neighbors" flag is unknown, palettes built without it"
//   tagchain_app.py          "TAGCHAIN-WARN <step>: <the step's own line>" (any of the above, or a line this class does not know: log only)
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace H2GpuLightmapper.Core.Run
{
    public sealed class QualityWarningInfo
    {
        /// <summary>"directions", "texture", "probes", "palettes", "constants" or "other" (a chain warning this class does not know).</summary>
        public string Kind;
        /// <summary>The reason, the texture's path, or the whole line ("other").</summary>
        public string Detail;
        /// <summary>The tags-only chain said it.</summary>
        public bool FromChain;
        public string Key { get { return Kind == "texture" || Kind == "other" ? Kind + ":" + Detail.ToLowerInvariant() : Kind; } }
    }

    public static class QualityWarning
    {
        public const string WarnPrefix = "WARNING: this bake used a fallback";
        public const string ChainPrefix = "TAGCHAIN-WARN ";

        private static readonly Regex Directions = new Regex(@"shared-edge direction pooling unavailable\s*\((?<d>.*)\)\s*--", RegexOptions.Compiled);
        private static readonly Regex Texture = new Regex(@"re-processed bitmap group NOT modelled\s*\(.*\):\s*(?<d>.+?)\s+--\s+its tag pixels", RegexOptions.Compiled);
        private static readonly Regex Probes = new Regex(@"near-point terms are LEFT OUT", RegexOptions.Compiled);
        private static readonly Regex Palettes = new Regex(@"no scenario found: the .* flag is unknown, palettes built without it", RegexOptions.Compiled);
        private static readonly Regex Constants = new Regex(@"could not read the root constants of\s+(?<d>.*?)\s+--\s+defaults", RegexOptions.Compiled);

        /// <summary>Is this output line one of the quality fallbacks? Null when it is not (and for the shell's own warning).</summary>
        public static QualityWarningInfo Detect(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            string t = line.Trim();
            if (t.StartsWith(WarnPrefix, StringComparison.Ordinal) || t.StartsWith("*** " + WarnPrefix, StringComparison.Ordinal)) return null;
            bool chain = t.StartsWith(ChainPrefix, StringComparison.Ordinal);
            if (chain) t = t.Substring(ChainPrefix.Length).Trim();
            Match m;
            if ((m = Directions.Match(t)).Success) return new QualityWarningInfo { Kind = "directions", Detail = m.Groups["d"].Value, FromChain = chain };
            if ((m = Texture.Match(t)).Success) return new QualityWarningInfo { Kind = "texture", Detail = m.Groups["d"].Value, FromChain = chain };
            if (Probes.IsMatch(t)) return new QualityWarningInfo { Kind = "probes", Detail = "", FromChain = chain };
            if (Palettes.IsMatch(t)) return new QualityWarningInfo { Kind = "palettes", Detail = "", FromChain = chain };
            if ((m = Constants.Match(t)).Success) return new QualityWarningInfo { Kind = "constants", Detail = m.Groups["d"].Value, FromChain = chain };
            return chain ? new QualityWarningInfo { Kind = "other", Detail = t, FromChain = true } : null;
        }

        /// <summary>The visible warning for the log (one line).</summary>
        public static string WarningText(QualityWarningInfo w)
        {
            switch (w.Kind)
            {
                case "directions": return WarnPrefix + ": the light directions use the older lookup, so bumpy surfaces can show lines where pieces meet. Reason: " + w.Detail;
                case "texture": return WarnPrefix + ": the texture " + w.Detail + " is read differently than the original tool reads it, so light bounced off it can be slightly off.";
                case "probes": return WarnPrefix + ": the light probes were made without the extra light of nearby point and spot lights (lightenv_shadow.exe is missing).";
                case "palettes": return WarnPrefix + ": the scenario was not found, so the lightmap's colour palettes were made without smoothing them with their neighbours.";
                case "constants": return WarnPrefix + ": the lightmap tag's brightness settings could not be read, so the default ones are used: " + w.Detail;
                default: return "WARNING from the capture made from the tags: " + w.Detail;
            }
        }

        /// <summary>The sentences for the run summary, one per kind; "other" is in the log only.</summary>
        public static List<string> Summary(IEnumerable<QualityWarningInfo> seen)
        {
            var r = new List<string>();
            var all = seen.ToList();
            foreach (var w in all.Where(x => x.Kind == "directions").Take(1)) r.Add("WARNING: the light directions use the older lookup (" + w.Detail + ")");
            var tex = all.Where(x => x.Kind == "texture").ToList();
            if (tex.Count > 0) r.Add("WARNING: " + tex.Count + (tex.Count == 1 ? " texture is" : " textures are") + " read differently than the original tool reads " + (tex.Count == 1 ? "it (" : "them (first: ") + tex[0].Detail + ")");
            if (all.Any(x => x.Kind == "probes")) r.Add("WARNING: the light probes were made without the extra light of nearby point and spot lights");
            if (all.Any(x => x.Kind == "palettes")) r.Add("WARNING: the scenario was not found; the colour palettes were made without smoothing");
            if (all.Any(x => x.Kind == "constants")) r.Add("WARNING: the lightmap tag's brightness settings could not be read; default ones were used");
            return r;
        }
    }
}
