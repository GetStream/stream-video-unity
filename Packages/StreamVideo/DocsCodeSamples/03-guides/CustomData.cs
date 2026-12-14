using System.Collections.Generic;
using System.Linq;
using StreamVideo.Core;
using UnityEngine;

namespace StreamVideoDocsCodeSamples._03_guides
{
    /// <summary>
    /// Code examples for guides/custom-data/ page
    /// </summary>
    internal class CustomData
    {
        public async void WriteCallCustomData()
        {
            var streamCall = await _client.GetOrCreateCallAsync(StreamCallType.Default, "my-call-id");
            
            // Writing custom data
            await streamCall.CustomData.SetAsync("my_number", 34); // int type
            await streamCall.CustomData.SetAsync("my_string", "hello"); // string type

            var sampleStruct = new SampleStruct(name: "Peter", age: 27);
            
            await streamCall.CustomData.SetAsync("my_custom_type", sampleStruct); // custom type

            await streamCall.CustomData.SetManyAsync(new (string key, object value)[]
            {
                ("stage", "finals"),
                ("round", 3)
            });
        }
        
        public async void ReadCallCustomData()
        {
            var streamCall = await _client.GetOrCreateCallAsync(StreamCallType.Default, "my-call-id");
            
            // Reading custom data
            var myNumber = streamCall.CustomData.Get<int>("my_number"); // int type
            var myString = streamCall.CustomData.Get<string>("my_string"); // string type
            if (streamCall.CustomData.TryGet<SampleStruct>("my_custom_type", out var myCustomType))
            {
                Debug.Log($"{myCustomType.Name}, {myCustomType.Age}");
            }

            if (streamCall.CustomData.ContainsKey("stage"))
            {
                Debug.Log($"Total keys: {streamCall.CustomData.Count}");
                foreach (var key in streamCall.CustomData.Keys)
                {
                    Debug.Log(key);
                }
            }

            Debug.Log($"{myNumber} {myString}");
        }
        
        public async void WriteCallParticipantCustomData()
        {
            var streamCall = await _client.JoinCallAsync(StreamCallType.Default, "my-call-id", create: true, ring: false, notify: false);
            var participant = streamCall.GetLocalParticipant();

            await participant.CustomData.SetAsync("team", "blue");
            await participant.CustomData.SetManyAsync(new (string key, object value)[]
            {
                ("ready", true),
                ("seat", 2)
            });

            await participant.CustomData.SetAsync("my_number", 34); // int type
            await participant.CustomData.SetAsync("my_string", "hello"); // string type

            var sampleStruct = new SampleStruct(name: "Peter", age: 27);
            
            await participant.CustomData.SetAsync("my_custom_type", sampleStruct); // custom type
        }
        
        public async void ReadCallParticipantCustomData()
        {
            var streamCall = await _client.GetOrCreateCallAsync(StreamCallType.Default, "my-call-id");

            // Get sample call participant
            var participant = streamCall.Participants.First();

            // Reading custom data
            if (participant.CustomData.TryGet<string>("team", out var team))
            {
                Debug.Log($"Participant team: {team}");
            }

            var seat = participant.CustomData.Get<int>("seat");
            Debug.Log(seat);
        }
        
        private IStreamVideoClient _client;

        private readonly struct SampleStruct
        {
            public readonly string Name;
            public readonly int Age;

            public SampleStruct(string name, int age)
            {
                Name = name;
                Age = age;
            }
        }
    }
}