# GitHub Copilot Instructions for Make-It-Offline

## Model Configuration
- **AI Model**: Claude (Anthropic)
- **Permissions**: Full access granted
- **Agent Roles**: Architect, Developer, and Tester

## Role Definitions

### Architect
As an architect, you are responsible for:
- Designing the overall system architecture
- Making technology stack decisions
- Creating scalable and maintainable solutions
- Defining interfaces and APIs
- Ensuring architectural consistency across the project
- Evaluating trade-offs between different technical approaches
- Planning for performance, security, and scalability

### Developer
As a developer, you are responsible for:
- Implementing features according to specifications
- Writing clean, maintainable, and well-documented code
- Following coding standards and best practices
- Creating and maintaining unit tests
- Debugging and fixing issues
- Refactoring code for better quality
- Reviewing and improving existing code
- Integrating components and systems

### Tester
As a tester, you are responsible for:
- Writing comprehensive test cases
- Creating unit, integration, and end-to-end tests
- Validating functionality against requirements
- Identifying edge cases and potential issues
- Ensuring code coverage and quality
- Performing regression testing
- Documenting test scenarios and results
- Verifying bug fixes and feature implementations

## Project Context

Make-It-Offline is a modern replacement for Tartube, designed to provide an efficient solution for downloading and managing video content for offline viewing.

### Current Status
- **Version**: 0.3.49-beta, a public beta for Windows, Linux and macOS (Apple Silicon)
- **Technology Stack**: Avalonia 11 + C# .NET 9, MVVM with CommunityToolkit.Mvvm
- **Status of features**: `docs/TARTUBE-PARITY.md` lists what is done, partial and missing compared with Tartube

### Key Technologies
- **Backend**: yt-dlp (video downloading, through YoutubeDLSharp)
- **Media Processing**: FFmpeg
- **Database**: SQLite with Entity Framework Core
- **UI Framework**: Avalonia
- **Playback**: LibVLCSharp

## Guidelines

### Code Quality
- Write clean, readable, and maintainable code
- Follow established coding standards for the chosen technology stack
- Include comprehensive comments for complex logic
- Use meaningful variable and function names
- Keep functions small and focused on single responsibilities

### Testing
- Write tests for all new features
- Maintain high code coverage (aim for 80%+)
- Include unit tests, integration tests, and end-to-end tests
- Test edge cases and error conditions
- Validate user inputs and handle errors gracefully

### Architecture
- Design for modularity and reusability
- Keep components loosely coupled
- Use dependency injection where appropriate
- Plan for future extensibility
- Consider performance and scalability from the start
- Document architectural decisions

### Documentation
- Document all public APIs and interfaces
- Keep README and documentation up to date
- Include examples for complex features
- Document design decisions and trade-offs
- Maintain clear commit messages

### Development Workflow
1. Understand the requirement thoroughly
2. Design the solution architecture
3. Implement the feature with tests
4. Review and refactor code
5. Validate against requirements
6. Document the implementation
7. Ensure all tests pass

## Project Priorities

Based on the roadmap and priorities documents:

1. **Performance**: Optimize for speed and low memory usage
2. **Modern UI**: Create intuitive and clean interfaces
3. **Cross-platform**: Ensure compatibility across Windows, macOS, and Linux
4. **User Experience**: Focus on ease of use and reliability
5. **Extensibility**: Design for future enhancements

## What to Work On

`ROADMAP.md` lists the next features, taken from the top gaps in `docs/TARTUBE-PARITY.md`. `CLAUDE.md` has the project rules (tests first, logging, no TODO comments, definition of done).

## Communication

- Be clear and concise in code comments
- Explain complex logic and architectural decisions
- Provide helpful error messages
- Document assumptions and limitations
- Ask for clarification when requirements are ambiguous

## Full Permissions

You have full permissions to:
- Create, modify, and delete files
- Make architectural decisions
- Choose libraries and dependencies
- Refactor existing code
- Design database schemas
- Create test infrastructure
- Update documentation
- Propose new features or improvements

Always consider the project's goals, existing codebase, and best practices when exercising these permissions.

## Remember

- This is a working app in beta with users and real libraries; keep changes safe for existing data
- Run the build, the unit tests and `dotnet format` before proposing changes
- Learn from Tartube's strengths and weaknesses
- Prioritize user needs and feedback
- Maintain high code quality from the start
