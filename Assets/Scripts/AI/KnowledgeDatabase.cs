using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DeliveryRouting
{
    /// <summary>
    /// Simple knowledge base for the chatbot, as in the workshop "Unity Gemini API Example"
    /// (section 8, a simple version of Retrieval-Augmented Generation). Each entry has a topic
    /// and the facts for that topic. RetrieveRelevantInfo uses naive keyword matching to pick
    /// the entries that fit the question; only those are added to the Gemini prompt.
    /// Change from the workshop: each topic has a few keywords (not only its name), the match
    /// ignores upper/lower case and only counts at the start of a word, and every matching entry is returned, not only the first.
    /// Retrieval-Augmented Generation (RAG): before asking the language model, look up our own facts that
    /// match the question and paste them into the prompt. The model then answers from those facts
    /// instead of guessing.
    /// </summary>
    public static class KnowledgeDatabase
    {
        /// <summary>The facts. Key: topic name. Value: the text added to the prompt when the topic matches.</summary>
        public static Dictionary<string, string> Data = new Dictionary<string, string>()
        {
            { "Depot", "Depot hours: Mon-Fri 07:00-21:00, Sat 08:00-18:00, Sun closed. " +
                "The van starts every run at the depot and returns there at the end." },
            { "Delivery windows", "Delivery windows: morning 08:00-12:00, afternoon 12:00-17:00, evening 17:00-20:00. " +
                "Average delivery stop time: 3 minutes. A typical route for 10 stops takes about 15-20 minutes." },
            { "Heavy parcels", "Parcels heavier than 20 kg need a second courier; the app flags them automatically." },
            { "Route", "The stop order is planned with ant colony optimisation (ACO). " +
                "If a road is closed, the route is re-planned automatically from where the van is. " +
                "Routes with fewer traffic lights are preferred because each light adds expected waiting time." },
            { "Traffic lights", "The van stops at red, and at amber when it can stop in time. " +
                "Lights follow the UK sequence every 40 seconds: 20 s green, 3 s amber, 15.5 s red, 1.5 s red and amber together, then green. Red and amber together means stop." },
            { "Warehouses", "The van carries at most 10 parcels. Warehouses hold stock; the van loads there " +
                "and unloads parcels it collected from pickup stops." },
            { "Contact", "The courier can be contacted through the app's help panel." },
        };

        /// <summary>Extra words that also select a topic (lower case).</summary>
        public static Dictionary<string, string[]> Keywords = new Dictionary<string, string[]>()
        {
            { "Depot", new[] { "depot", "open", "close", "hours" } },
            { "Delivery windows", new[] { "window", "when", "time", "how long", "arrive" } },
            { "Heavy parcels", new[] { "heavy", "weight", "kg" } },
            { "Route", new[] { "route", "order", "aco", "ant", "closed", "closure", "plan" } },
            { "Traffic lights", new[] { "light", "signal", "red", "amber", "green" } },
            { "Warehouses", new[] { "warehouse", "capacity", "load", "pickup", "pick up", "collect", "stock" } },
            { "Contact", new[] { "contact", "help", "courier", "phone" } },
        };

        /// <summary>Returns the facts of every topic whose name or keyword appears in the query, or "".</summary>
        public static string RetrieveRelevantInfo(string query)
        {
            if (string.IsNullOrEmpty(query)) return "";
            // Lower case, punctuation turned into spaces, so a keyword is matched at the start of a word
            // ("red" matches "red light" but not "delivered").
            string cleanQuery = " " + Regex.Replace(query.ToLowerInvariant(), "[^a-z0-9 ]", " ");
            var found = new List<string>();   // facts of every matching topic

            // Naive keyword matching.
            foreach (var topic in Data.Keys)
            {
                bool match = cleanQuery.Contains(" " + topic.ToLowerInvariant());
                if (!match && Keywords.TryGetValue(topic, out string[] words))
                {
                    foreach (string word in words)
                    {
                        if (cleanQuery.Contains(" " + word)) { match = true; break; }
                    }
                }
                if (match) found.Add(Data[topic]);
            }
            return string.Join("\n", found);
        }
    }
}
