namespace BloodLink.Domain.Enums;

public enum BloodGroup
{
    A_POS,
    A_NEG,
    B_POS,
    B_NEG,
    AB_POS,
    AB_NEG,
    O_POS,
    O_NEG
}

public enum RequestStatus
{
    Open,
    PartiallyFilled,
    Fulfilled,
    Cancelled,
    Expired
}

public enum Urgency
{
    Critical,
    Urgent,
    Normal
}

public enum UserRole
{
    Donor,
    Hospital,
    Admin,
    Recipient
}

public enum AppointmentStatus
{
    Booked,
    Rescheduled,
    Completed,
    Cancelled,
    NoShow
}

public enum ResponseStatus
{
    Confirmed,
    Declined,
    Withdrawn
}

public enum AccidentSeverity
{
    Minor,
    Serious,
    Critical
}

public enum AccidentStatus
{
    Reported,
    Verified,
    Resolved,
    Rejected
}

public enum AgentRunStatus
{
    Running,
    Completed,
    Failed
}

public enum Disease
{
    Anemia,
    Diabetes
}
