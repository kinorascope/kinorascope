"""Report a wrong AI verdict (Microsoft Store policy 11.16): the link on every verdict of a film's page and the question that shows
the report and opens it as an e-mail or a GitHub issue. Merged into Strings.resx by strings.py."""

STRINGS = {
    "Report_Link": "Report a wrong verdict…",
    "Report_LinkHint": "Tell the developer that this verdict is wrong or inappropriate — you see the report before anything is sent.",
    "Report_Title": "Report a wrong AI verdict",
    "Report_Intro": (
        "This verdict was written by an AI (Claude). If it is wrong or inappropriate, send this report to the developer — write what is "
        "wrong in its first line. Reports help to improve the instructions the app gives Claude. To correct the verdict for yourself, use "
        "Your verdict on this page: it always overrides the AI's score."
    ),
    "Report_TextName": "Report text",
    "Report_Privacy": (
        "The report holds only the verdict, the model and the app's version — not the film's title, its files or its frames. "
        "An e-mail goes only to the developer; a GitHub issue is public."
    ),
    "Report_ByMail": "Send by e-mail",
    "Report_ByIssue": "Open a GitHub issue",
    "Report_Close": "Close",
    "Report_NotSetUp": (
        "The developer's e-mail address and GitHub page are not set in this version yet. Select the text above and copy it (Ctrl+C) "
        "to keep it."
    ),
    "Report_MailOpened": "Your e-mail program opens with the report — add what is wrong and send it.",
    "Report_MailFailed": "No e-mail program opened. Copy the text of the report and send it from your own mail.",
    "Report_IssueOpened": "The new issue opens in your browser — add what is wrong and submit it (it needs a GitHub account).",
}
