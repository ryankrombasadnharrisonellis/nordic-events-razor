using NordicEvents.Web.Data;

namespace NordicEvents.Web.Services;

// Design requests: the board's columns and the kinds of request (client/src/lib/materials.jsx + server/routes/materials.js)
public static class DesignRules
{
    public static readonly DesignJobStatus[] Statuses = [DesignJobStatus.New, DesignJobStatus.InDesign, DesignJobStatus.InReview, DesignJobStatus.MakingEdits, DesignJobStatus.Done, DesignJobStatus.NotNow];
    public static string StatusLabel(DesignJobStatus s) => s switch
    {
        DesignJobStatus.New => "To do",
        DesignJobStatus.InDesign => "In design",
        DesignJobStatus.InReview => "In review",
        DesignJobStatus.MakingEdits => "Making edits",
        DesignJobStatus.Done => "Done",
        _ => "Not needed",
    };
    public static readonly string[] Types = ["Adapt for this event", "New banner", "New backlit / large banner", "New poster", "New special offer", "New test focus", "Change to an existing item", "Other"];
    public static readonly DesignJobStatus[] Open = [DesignJobStatus.New, DesignJobStatus.InDesign, DesignJobStatus.InReview, DesignJobStatus.MakingEdits];
}
